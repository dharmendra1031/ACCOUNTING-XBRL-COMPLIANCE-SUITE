using Microsoft.Data.SqlClient;
using System.Data;
using System.Text.Json;

record AccountInput(string? Code, string? NameEn, string? NameAr, string? ParentId, string? AccountType,
    string? NormalSide, bool? Postable, bool? Active, bool ControlAccount, bool CashBank, string? Version);
sealed record AccountRow(string Id, string CompanyId, string Code, string NameEn, string NameAr, string? ParentId,
    string AccountType, string NormalSide, bool Postable, bool Active, bool ControlAccount, bool CashBank,
    string Currency, string Version);

static class AccountApi
{
    public static void Map(RouteGroupBuilder group, string db)
    {
        const string path = "/{companyId:long:min(1)}/accounts";
        group.MapGet(path, (HttpContext ctx, string? q) => Execute(db, ctx, q: q));
        group.MapGet(path + "/{id:long:min(1)}/audit", (Func<HttpContext, Task<IResult>>)(ctx => Execute(db,ctx,auditHistory:true)));
        group.MapPost(path, (HttpContext ctx, AccountInput body) => Execute(db, ctx, input: body));
        group.MapPut(path + "/{id:long:min(1)}", (HttpContext ctx, AccountInput body) => Execute(db, ctx, input: body));
    }

    private static async Task<IResult> Execute(string db, HttpContext ctx, AccountInput? input = null, string? q = null, bool auditHistory = false)
    {
        ctx.Response.Headers.CacheControl = "no-store";
        var tenant = long.Parse(ctx.User.FindFirst("tenant_id")!.Value);
        var company = long.Parse(ctx.Request.RouteValues["companyId"]!.ToString()!);
        long.TryParse(ctx.Request.RouteValues["id"]?.ToString(), out var id);
        const string scope = "TenantId=@tenant AND CompanyId=@company";
        var ct = ctx.RequestAborted;
        if (q?.Length > 160) return Results.BadRequest("INVALID_SEARCH");
        var actor = ctx.User.FindFirst("sub")?.Value;
        if (input is not null && (string.IsNullOrWhiteSpace(actor) || actor.Length > 200)) return Results.Forbid();
        try
        {
            await using var conn = new SqlConnection(db);
            await conn.OpenAsync(ct);
            await using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);

            SqlCommand Command(string sql, params (string Name, SqlDbType Type, object Value)[] parameters)
            {
                var cmd = new SqlCommand(sql, conn, tx);
                cmd.Parameters.Add("@tenant", SqlDbType.BigInt).Value = tenant;
                cmd.Parameters.Add("@company", SqlDbType.BigInt).Value = company;
                foreach (var (name, type, value) in parameters)
                    cmd.Parameters.Add(name, type).Value = value;
                return cmd;
            }
            async Task<bool> Exists(string sql, params (string, SqlDbType, object)[] args)
            {
                await using var cmd = Command(sql, args);
                return await cmd.ExecuteScalarAsync(ct) is not null;
            }
            var hint = input is null ? "WITH (HOLDLOCK)" : "WITH (UPDLOCK,HOLDLOCK)";
            if (!await Exists($"SELECT 1 FROM dbo.DirectoryRecords {hint} WHERE TenantId=@tenant AND Id=@company AND CompanyId IS NULL"))
                return Results.NotFound();

            async Task<List<AccountRow>> Read(long filterId = 0, string query = "")
            {
                await using var cmd = Command($"SELECT Id,CompanyId,Code,NameEn,NameAr,ParentId,AccountType,NormalSide,Postable,Active,ControlAccount,CashBank,Currency,Revision FROM dbo.ChartAccounts WHERE {scope} AND (@id=0 OR Id=@id) AND (@q=N'' OR CHARINDEX(@q,Code COLLATE Latin1_General_100_CI_AS)>0 OR CHARINDEX(@q,NameEn COLLATE Latin1_General_100_CI_AS)>0 OR CHARINDEX(@q,NameAr)>0) ORDER BY Code,Id",
                    ("@id",SqlDbType.BigInt,filterId), ("@q",SqlDbType.NVarChar,query));
                await using var reader = await cmd.ExecuteReaderAsync(ct);
                var rows = new List<AccountRow>();
                while (await reader.ReadAsync(ct))
                    rows.Add(new(reader.GetInt64(0).ToString(),reader.GetInt64(1).ToString(),reader.GetString(2),
                        reader.GetString(3),reader.GetString(4),reader.IsDBNull(5) ? null : reader.GetInt64(5).ToString(),
                        reader.GetString(6),reader.GetString(7),reader.GetBoolean(8),reader.GetBoolean(9),
                        reader.GetBoolean(10),reader.GetBoolean(11),reader.GetString(12),reader.GetInt64(13).ToString()));
                return rows;
            }
            if (auditHistory)
            {
                if ((await Read(id)).Count == 0) return Results.NotFound();
                await using var cmd = Command($"SELECT Actor,ChangedAt,BeforeJson,AfterJson FROM dbo.ChartAccountAudit WHERE {scope} AND AccountId=@id ORDER BY Id", ("@id",SqlDbType.BigInt,id));
                var history = new List<object>();
                await using (var reader = await cmd.ExecuteReaderAsync(ct))
                    while (await reader.ReadAsync(ct)) history.Add(new { actor=reader.GetString(0), changedAt=DateTime.SpecifyKind(reader.GetDateTime(1),DateTimeKind.Utc), before=reader.IsDBNull(2) ? null : JsonSerializer.Deserialize<AccountRow>(reader.GetString(2)), after=JsonSerializer.Deserialize<AccountRow>(reader.GetString(3)) });
                await tx.CommitAsync(ct);
                return Results.Ok(history);
            }
            if (input is null)
            {
                var rows = await Read(query: q?.Trim() ?? "");
                await tx.CommitAsync(ct);
                return Results.Ok(rows);
            }
            var old = id == 0 ? null : (await Read(id)).SingleOrDefault();
            if (id != 0 && old is null) return Results.NotFound();
            if (old is not null && old.Version != input.Version) return Results.Conflict("STALE_VERSION");

            string code = input.Code?.Trim() ?? "", en = input.NameEn?.Trim() ?? "", ar = input.NameAr?.Trim() ?? "";
            if (code.Length is 0 or >40 || en.Length is 0 or >160 || ar.Length >160 ||
                input.AccountType is not ("Asset" or "Liability" or "Equity" or "Revenue" or "Expense") ||
                input.NormalSide is not ("Debit" or "Credit") || input.Postable is null || input.Active is null)
                return Results.BadRequest("INVALID_ACCOUNT");
            if (!input.Postable.Value && (input.ControlAccount || input.CashBank))
                return Results.BadRequest("GROUP_FLAGS");
            long parent = 0;
            if (input.ParentId is not null)
            {
                if (!long.TryParse(input.ParentId,out parent) || parent <=0 || parent == id)
                    return Results.BadRequest("INVALID_PARENT");
                var p = (await Read(parent)).SingleOrDefault();
                if (p is null || p.Postable || p.AccountType != input.AccountType || (input.Active.Value && !p.Active))
                    return Results.BadRequest("INVALID_PARENT");
                if (id != 0 && await Exists($@";WITH Ancestors AS (
                    SELECT Id,ParentId FROM dbo.ChartAccounts WHERE {scope} AND Id=@parent
                    UNION ALL
                    SELECT a.Id,a.ParentId FROM dbo.ChartAccounts a JOIN Ancestors n ON a.Id=n.ParentId
                    WHERE a.TenantId=@tenant AND a.CompanyId=@company
                ) SELECT 1 FROM Ancestors WHERE Id=@id OPTION(MAXRECURSION 32767)",
                    ("@parent",SqlDbType.BigInt,parent),("@id",SqlDbType.BigInt,id)))
                    return Results.Conflict("PARENT_CYCLE");
            }
            if (id != 0 && await Exists($"SELECT 1 FROM dbo.ChartAccounts WHERE {scope} AND ParentId=@id AND (@postable=1 OR AccountType<>@type OR (@active=0 AND Active=1))",
                ("@id",SqlDbType.BigInt,id),("@postable",SqlDbType.Bit,input.Postable.Value),
                ("@type",SqlDbType.VarChar,input.AccountType),("@active",SqlDbType.Bit,input.Active.Value)))
                return Results.Conflict("DEPENDENT_ACCOUNTS");

            var sql = id == 0
                ? "INSERT dbo.ChartAccounts(TenantId,CompanyId,ParentId,Code,NameEn,NameAr,AccountType,NormalSide,Postable,Active,ControlAccount,CashBank) OUTPUT inserted.Id VALUES(@tenant,@company,@parent,@code,@en,@ar,@type,@side,@postable,@active,@control,@cash)"
                : $"UPDATE dbo.ChartAccounts SET ParentId=@parent,Code=@code,NameEn=@en,NameAr=@ar,AccountType=@type,NormalSide=@side,Postable=@postable,Active=@active,ControlAccount=@control,CashBank=@cash,Revision=Revision+1 OUTPUT inserted.Id WHERE {scope} AND Id=@id";
            await using var write = Command(sql, ("@id",SqlDbType.BigInt,id), ("@parent",SqlDbType.BigInt,parent==0 ? DBNull.Value : parent),
                ("@code",SqlDbType.NVarChar,code),("@en",SqlDbType.NVarChar,en),("@ar",SqlDbType.NVarChar,ar),
                ("@type",SqlDbType.VarChar,input.AccountType),("@side",SqlDbType.VarChar,input.NormalSide),
                ("@postable",SqlDbType.Bit,input.Postable.Value),("@active",SqlDbType.Bit,input.Active.Value),
                ("@control",SqlDbType.Bit,input.ControlAccount),("@cash",SqlDbType.Bit,input.CashBank));
            id = (long)(await write.ExecuteScalarAsync(ct))!;
            var saved = (await Read(id)).Single();
            await using var audit = Command("INSERT dbo.ChartAccountAudit(TenantId,CompanyId,AccountId,Actor,BeforeJson,AfterJson) VALUES(@tenant,@company,@id,@actor,@before,@after)",
                ("@id",SqlDbType.BigInt,id),("@actor",SqlDbType.NVarChar,actor!),
                ("@before",SqlDbType.NVarChar,old is null ? DBNull.Value : JsonSerializer.Serialize(old)),
                ("@after",SqlDbType.NVarChar,JsonSerializer.Serialize(saved)));
            await audit.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
            return Results.Ok(saved);
        }
        catch(SqlException ex) when(ex.Number is 2601 or 2627) { return Results.Conflict("DUPLICATE_CODE"); }
        catch(SqlException) { return Results.StatusCode(503); }
    }
}
