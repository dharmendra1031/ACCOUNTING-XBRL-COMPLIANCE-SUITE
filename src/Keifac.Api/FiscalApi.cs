using Microsoft.Data.SqlClient;
using System.Data;

record FiscalInput(string? Code, DateOnly StartDate, DateOnly EndDate, string? FiscalYearId = null, string? Version = null);
record FiscalRequest(string? Action, string? Reason, string? Version);
sealed record FiscalRow(string Id, string CompanyId, string Code, string StartDate, string EndDate,
    string Version, string? FiscalYearId = null, string? State = null, string? PendingAction = null);

static class FiscalApi
{
    public static void Map(RouteGroupBuilder group, string db)
    {
        foreach (var period in new[] { false, true })
        {
            var path = "/{companyId:long:min(1)}/" + (period ? "fiscal-periods" : "fiscal-years");
            group.MapGet(path, (Func<HttpContext, Task<IResult>>)(ctx => Execute(db, ctx, period)));
            group.MapPost(path, (HttpContext ctx, FiscalInput body) => Execute(db, ctx, period, body));
            group.MapPut(path + "/{id:long:min(1)}", (HttpContext ctx, FiscalInput body) => Execute(db, ctx, period, body));
        }
        group.MapPost("/{companyId:long:min(1)}/fiscal-periods/{id:long:min(1)}/requests",
            (HttpContext ctx, FiscalRequest body) => Execute(db, ctx, true, request: body));
    }

    private static async Task<IResult> Execute(string db, HttpContext ctx, bool period, FiscalInput? input = null, FiscalRequest? request = null)
    {
        ctx.Response.Headers.CacheControl = "no-store";
        var tenant = long.Parse(ctx.User.FindFirst("tenant_id")!.Value);
        var company = long.Parse(ctx.Request.RouteValues["companyId"]!.ToString()!);
        long.TryParse(ctx.Request.RouteValues["id"]?.ToString(), out var id);
        var table = period ? "dbo.FiscalPeriods" : "dbo.FiscalYears";
        const string scope = "TenantId=@tenant AND CompanyId=@company";
        var ct = ctx.RequestAborted;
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
            // Every fiscal mutation takes the same company row lock before validating ranges.
            var companyHint = input is not null || request is not null ? "WITH (UPDLOCK,HOLDLOCK)" : "WITH (HOLDLOCK)";
            if (!await Exists($"SELECT 1 FROM dbo.DirectoryRecords {companyHint} WHERE TenantId=@tenant AND Id=@company AND CompanyId IS NULL"))
                return Results.NotFound();

            async Task<List<FiscalRow>> Read(long filterId = 0)
            {
                var extra = period ? ",FiscalYearId,State,(SELECT Action FROM dbo.FiscalPeriodRequests r WHERE r.TenantId=f.TenantId AND r.CompanyId=f.CompanyId AND r.PeriodId=f.Id AND r.WithdrawnAt IS NULL)" : "";
                await using var cmd = Command($"SELECT Id,CompanyId,Code,StartDate,EndDate,Revision{extra} FROM {table} f WHERE {scope} AND (@id=0 OR Id=@id) ORDER BY StartDate,Id",
                    ("@id", SqlDbType.BigInt, filterId));
                await using var reader = await cmd.ExecuteReaderAsync(ct);
                var rows = new List<FiscalRow>();
                while (await reader.ReadAsync(ct))
                    rows.Add(new(reader.GetInt64(0).ToString(), reader.GetInt64(1).ToString(), reader.GetString(2),
                        reader.GetDateTime(3).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                        reader.GetDateTime(4).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                        reader.GetInt64(5).ToString(), period ? reader.GetInt64(6).ToString() : null,
                        period ? reader.GetString(7) : null, period && !reader.IsDBNull(8) ? reader.GetString(8) : null));
                return rows;
            }
            if (input is null && request is null)
            {
                var rows = await Read();
                await tx.CommitAsync(ct);
                return Results.Ok(rows);
            }

            var old = id == 0 ? null : (await Read(id)).SingleOrDefault();
            if (id != 0 && old is null) return Results.NotFound();
            var version = input?.Version ?? request?.Version;
            if (old is not null && old.Version != version) return Results.Conflict("STALE_VERSION");

            if (request is not null)
            {
                var actor = ctx.User.FindFirst("sub")?.Value;
                var reason = request.Reason?.Trim() ?? "";
                if (string.IsNullOrWhiteSpace(actor) || actor.Length > 200) return Results.Forbid();
                if (reason.Length is 0 or > 500) return Results.BadRequest("REASON_REQUIRED");
                if (old is null) return Results.NotFound();
                if (request.Action == "Withdraw")
                {
                    await using var cmd = Command($"UPDATE dbo.FiscalPeriodRequests SET WithdrawnAt=SYSUTCDATETIME(), WithdrawReason=@reason WHERE {scope} AND PeriodId=@id AND WithdrawnAt IS NULL AND Actor COLLATE Latin1_General_100_BIN2=@actor",
                        ("@id", SqlDbType.BigInt, id), ("@reason", SqlDbType.NVarChar, reason), ("@actor", SqlDbType.NVarChar, actor));
                    if (await cmd.ExecuteNonQueryAsync(ct) != 1) return Results.Conflict("NO_OWN_PENDING_REQUEST");
                }
                else
                {
                    if (old.PendingAction is not null || !((request.Action == "Lock" && old.State == "Open") || (request.Action == "Reopen" && old.State == "Closed")))
                        return Results.Conflict("INVALID_REQUEST_STATE");
                    await using var cmd = Command("INSERT dbo.FiscalPeriodRequests(TenantId,CompanyId,PeriodId,Action,Reason,Actor,RequestedVersion) VALUES(@tenant,@company,@id,@action,@reason,@actor,@version)",
                        ("@id", SqlDbType.BigInt, id), ("@action", SqlDbType.VarChar, request.Action!), ("@reason", SqlDbType.NVarChar, reason),
                        ("@actor", SqlDbType.NVarChar, actor), ("@version", SqlDbType.BigInt, long.Parse(old.Version)));
                    await cmd.ExecuteNonQueryAsync(ct);
                }
                await using var increment = Command($"UPDATE {table} SET Revision=Revision+1 WHERE {scope} AND Id=@id", ("@id", SqlDbType.BigInt, id));
                await increment.ExecuteNonQueryAsync(ct);
            }
            else if (input is not null)
            {
                var code = input.Code?.Trim() ?? "";
                if (code.Length is 0 or > 40 || input.StartDate == default || input.EndDate < input.StartDate)
                    return Results.BadRequest("INVALID_RANGE_OR_CODE");
                var start = input.StartDate.ToDateTime(TimeOnly.MinValue);
                var end = input.EndDate.ToDateTime(TimeOnly.MinValue);
                long year = 0;
                if (period)
                {
                    if (!long.TryParse(input.FiscalYearId, out year) || year <= 0) return Results.BadRequest("YEAR_REQUIRED");
                    if (!await Exists($"SELECT 1 FROM dbo.FiscalYears WHERE {scope} AND Id=@year AND StartDate<=@start AND EndDate>=@end",
                        ("@year", SqlDbType.BigInt, year), ("@start", SqlDbType.Date, start), ("@end", SqlDbType.Date, end)))
                        return Results.BadRequest("OUTSIDE_FISCAL_YEAR");
                    if (old is not null && (old.State != "Open" || old.PendingAction is not null || old.FiscalYearId != year.ToString()))
                        return Results.Conflict("PERIOD_PROTECTED");
                }
                else if (old is not null && await Exists($"SELECT 1 FROM dbo.FiscalPeriods p WHERE {scope} AND FiscalYearId=@id AND (StartDate<@start OR EndDate>@end OR State<>'Open' OR EXISTS(SELECT 1 FROM dbo.FiscalPeriodRequests r WHERE r.TenantId=p.TenantId AND r.CompanyId=p.CompanyId AND r.PeriodId=p.Id AND r.WithdrawnAt IS NULL))",
                    ("@id", SqlDbType.BigInt, id), ("@start", SqlDbType.Date, start), ("@end", SqlDbType.Date, end)))
                    return Results.Conflict("YEAR_HAS_PROTECTED_PERIODS");
                if (await Exists($"SELECT 1 FROM {table} WHERE {scope} AND Id<>@id AND StartDate<=@end AND EndDate>=@start",
                    ("@id", SqlDbType.BigInt,id), ("@start", SqlDbType.Date,start), ("@end", SqlDbType.Date,end)))
                    return Results.Conflict("OVERLAPPING_DATES");

                var sql = id == 0
                    ? $"INSERT {table}(TenantId,CompanyId,Code,StartDate,EndDate{(period ? ",FiscalYearId" : "")}) OUTPUT inserted.Id VALUES(@tenant,@company,@code,@start,@end{(period ? ",@year" : "")})"
                    : $"UPDATE {table} SET Code=@code,StartDate=@start,EndDate=@end,Revision=Revision+1 OUTPUT inserted.Id WHERE {scope} AND Id=@id";
                await using var write = Command(sql, ("@code",SqlDbType.NVarChar,code), ("@start",SqlDbType.Date,start),
                    ("@end",SqlDbType.Date,end), ("@id",SqlDbType.BigInt,id), ("@year",SqlDbType.BigInt,year));
                id = (long)(await write.ExecuteScalarAsync(ct))!;
            }
            var saved = (await Read(id)).Single();
            await tx.CommitAsync(ct);
            return Results.Ok(saved);
        }
        catch (SqlException ex) when (ex.Number is 2601 or 2627) { return Results.Conflict("DUPLICATE_CODE_OR_REQUEST"); }
        catch (SqlException) { return Results.StatusCode(503); }
    }
}
