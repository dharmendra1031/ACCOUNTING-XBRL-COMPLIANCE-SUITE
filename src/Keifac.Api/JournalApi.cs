using Microsoft.Data.SqlClient;
using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

record JournalLineInput(string? AccountId, string? Debit, string? Credit, string? Memo);
record JournalInput(string? PeriodId, string? BranchId, DateOnly PostingDate, string? VoucherType, string? Memo,
    string? RequestId, string? Version, JournalLineInput?[]? Lines);
sealed record JournalSummary(string Id,string CompanyId,string PeriodId,string? BranchId,string PostingDate,
    string VoucherType,string Memo,string Total,string Version,string Status="Draft",string? JournalNumber=null);
sealed record JournalLine(string AccountId,string Debit,string Credit,string Memo);
sealed record JournalDetail(JournalSummary Header,List<JournalLine> Lines);

static class JournalApi
{
    static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    static readonly Regex MoneyPattern = new(@"\A[0-9]{1,16}(\.[0-9]{1,3})?\z",RegexOptions.CultureInvariant);
    static string Money(decimal value) => value.ToString("0.000",Invariant);
    static bool Amount(string? text,out decimal value) {
        value=0;
        return text is not null && MoneyPattern.IsMatch(text) &&
            decimal.TryParse(text,NumberStyles.AllowDecimalPoint,Invariant,out value);
    }
    static bool Key(string? text,out long value) => long.TryParse(text,NumberStyles.None,Invariant,out value) && value>0;

    public static void Map(RouteGroupBuilder group,string db)
    {
        const string path="/{companyId:long:min(1)}/journals";
        group.MapGet(path,(Func<HttpContext,Task<IResult>>)(ctx=>Execute(db,ctx)));
        group.MapGet(path+"/{id:long:min(1)}",(Func<HttpContext,Task<IResult>>)(ctx=>Execute(db,ctx)));
        group.MapGet(path+"/{id:long:min(1)}/audit",(Func<HttpContext,Task<IResult>>)(ctx=>Execute(db,ctx,auditHistory:true)));
        group.MapPost(path,(HttpContext ctx,JournalInput body)=>Execute(db,ctx,body));
        group.MapPut(path+"/{id:long:min(1)}",(HttpContext ctx,JournalInput body)=>Execute(db,ctx,body));
    }

    static async Task<IResult> Execute(string db,HttpContext ctx,JournalInput? input=null,bool auditHistory=false)
    {
        ctx.Response.Headers.CacheControl="no-store";
        var tenant=long.Parse(ctx.User.FindFirst("tenant_id")!.Value);
        var company=long.Parse(ctx.Request.RouteValues["companyId"]!.ToString()!);
        long.TryParse(ctx.Request.RouteValues["id"]?.ToString(),out var id);
        var actor=ctx.User.FindFirst("sub")?.Value;
        if(input is not null && (string.IsNullOrWhiteSpace(actor)||actor.Length>200)) return Results.Forbid();
        const string scope="TenantId=@tenant AND CompanyId=@company";
        var ct=ctx.RequestAborted;
        try
        {
            await using var conn=new SqlConnection(db);
            await conn.OpenAsync(ct);
            await using var tx=(SqlTransaction)await conn.BeginTransactionAsync(ct);
            SqlCommand Command(string sql,params (string Name,SqlDbType Type,object Value)[] args)
            {
                var cmd=new SqlCommand(sql,conn,tx);
                cmd.Parameters.Add("@tenant",SqlDbType.BigInt).Value=tenant;
                cmd.Parameters.Add("@company",SqlDbType.BigInt).Value=company;
                foreach(var (name,type,value) in args)
                {
                    var parameter=cmd.Parameters.Add(name,type);
                    if(type==SqlDbType.Decimal) {parameter.Precision=22;parameter.Scale=3;}
                    parameter.Value=value;
                }
                return cmd;
            }
            async Task<bool> Exists(string sql,params (string,SqlDbType,object)[] args)
            {
                await using var cmd=Command(sql,args);
                return await cmd.ExecuteScalarAsync(ct) is not null;
            }
            var hint=input is null ? "WITH (HOLDLOCK)" : "WITH (UPDLOCK,HOLDLOCK)";
            if(!await Exists($"SELECT 1 FROM dbo.DirectoryRecords {hint} WHERE TenantId=@tenant AND Id=@company AND CompanyId IS NULL"))
                return Results.NotFound();

            async Task<List<JournalSummary>> Headers(long filter=0)
            {
                await using var cmd=Command($"SELECT Id,CompanyId,PeriodId,BranchId,PostingDate,VoucherType,Memo,Total,Revision FROM dbo.JournalDrafts WHERE {scope} AND (@id=0 OR Id=@id) ORDER BY PostingDate DESC,Id DESC",("@id",SqlDbType.BigInt,filter));
                await using var reader=await cmd.ExecuteReaderAsync(ct);
                var result=new List<JournalSummary>();
                while(await reader.ReadAsync(ct)) result.Add(new(reader.GetInt64(0).ToString(),reader.GetInt64(1).ToString(),
                    reader.GetInt64(2).ToString(),reader.IsDBNull(3)?null:reader.GetInt64(3).ToString(),
                    reader.GetDateTime(4).ToString("yyyy-MM-dd",Invariant),reader.GetString(5),reader.GetString(6),
                    Money(reader.GetDecimal(7)),reader.GetInt64(8).ToString()));
                return result;
            }
            async Task<JournalDetail?> Detail(long filter)
            {
                var header=(await Headers(filter)).SingleOrDefault();
                if(header is null) return null;
                await using var cmd=Command($"SELECT AccountId,Debit,Credit,Memo FROM dbo.JournalDraftLines WHERE {scope} AND JournalId=@id ORDER BY LineIndex",("@id",SqlDbType.BigInt,filter));
                await using var reader=await cmd.ExecuteReaderAsync(ct);
                var lines=new List<JournalLine>();
                while(await reader.ReadAsync(ct)) lines.Add(new(reader.GetInt64(0).ToString(),Money(reader.GetDecimal(1)),Money(reader.GetDecimal(2)),reader.GetString(3)));
                return new(header,lines);
            }
            if(input is null)
            {
                if(id==0)
                {
                    var headers=await Headers();
                    await tx.CommitAsync(ct);
                    return Results.Ok(headers);
                }
                var detail=await Detail(id);
                if(detail is null) return Results.NotFound();
                if(auditHistory)
                {
                    await using var cmd=Command($"SELECT Actor,ChangedAt,BeforeJson,AfterJson FROM dbo.JournalDraftAudit WHERE {scope} AND JournalId=@id ORDER BY Id",("@id",SqlDbType.BigInt,id));
                    var history=new List<object>();
                    await using(var reader=await cmd.ExecuteReaderAsync(ct))
                        while(await reader.ReadAsync(ct)) history.Add(new {actor=reader.GetString(0),changedAt=DateTime.SpecifyKind(reader.GetDateTime(1),DateTimeKind.Utc),
                            before=reader.IsDBNull(2)?null:JsonSerializer.Deserialize<JournalDetail>(reader.GetString(2)),after=JsonSerializer.Deserialize<JournalDetail>(reader.GetString(3))});
                    await tx.CommitAsync(ct);
                    return Results.Ok(history);
                }
                await tx.CommitAsync(ct);
                return Results.Ok(detail);
            }
            Guid requestId=Guid.Empty;
            if(id==0 && (!Guid.TryParseExact(input.RequestId,"D",out requestId)||requestId==Guid.Empty)) return Results.BadRequest("REQUEST_ID_REQUIRED");
            if(!Key(input.PeriodId,out var period)||input.PostingDate==default||
                input.VoucherType is not ("Journal" or "Opening" or "Adjustment" or "Accrual" or "Prepayment" or "Depreciation")||
                input.Lines is null||input.Lines.Length is <2 or >500) return Results.BadRequest("INVALID_HEADER");
            long branch=0;
            if(input.BranchId is not null && !Key(input.BranchId,out branch)) return Results.BadRequest("INVALID_BRANCH");
            string memo=input.Memo?.Trim()??"";
            if(memo.Length>500) return Results.BadRequest("MEMO_TOO_LONG");
            var normalized=new List<JournalLine>();
            decimal debit=0,credit=0;
            foreach(var line in input.Lines)
            {
                if(line is null||!Key(line.AccountId,out var account)||!Amount(line.Debit,out var dr)||!Amount(line.Credit,out var cr)||
                    !((dr>0&&cr==0)||(cr>0&&dr==0))||(line.Memo?.Trim().Length??0)>500)
                    return Results.BadRequest("INVALID_LINE");
                debit+=dr;credit+=cr;
                normalized.Add(new(account.ToString(),Money(dr),Money(cr),line.Memo?.Trim()??""));
            }
            if(debit!=credit||debit==0) return Results.BadRequest("UNBALANCED");
            var hash=SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new {period,branch,date=input.PostingDate,voucherType=input.VoucherType,memo,lines=normalized}));
            // Replay is checked before mutable master validation. It returns the same draft, never a second journal.
            if(id==0)
            {
                long existing=0;byte[]? recorded=null;
                await using(var cmd=Command($"SELECT Id,RequestHash FROM dbo.JournalDrafts WHERE {scope} AND RequestId=@request",("@request",SqlDbType.UniqueIdentifier,requestId)))
                await using(var reader=await cmd.ExecuteReaderAsync(ct))
                    if(await reader.ReadAsync(ct)){existing=reader.GetInt64(0);recorded=(byte[])reader.GetValue(1);}
                if(recorded is not null)
                {
                    if(!CryptographicOperations.FixedTimeEquals(hash,recorded)) return Results.Conflict("REQUEST_PAYLOAD_CONFLICT");
                    var replay=await Detail(existing);
                    await tx.CommitAsync(ct);
                    return Results.Ok(replay);
                }
            }
            var old=id==0?null:await Detail(id);
            if(id!=0&&old is null) return Results.NotFound();
            if(old is not null&&old.Header.Version!=input.Version) return Results.Conflict("STALE_VERSION");
            var date=input.PostingDate.ToDateTime(TimeOnly.MinValue);
            if(!await Exists($"SELECT 1 FROM dbo.FiscalPeriods WHERE {scope} AND Id=@period AND State='Open' AND StartDate<=@date AND EndDate>=@date",
                ("@period",SqlDbType.BigInt,period),("@date",SqlDbType.Date,date))) return Results.BadRequest("PERIOD_NOT_OPEN_OR_DATE");
            if(branch!=0&&!await Exists($"SELECT 1 FROM dbo.DirectoryRecords WHERE {scope} AND Id=@branch",("@branch",SqlDbType.BigInt,branch)))
                return Results.BadRequest("INVALID_BRANCH");
            // One server query verifies all distinct line accounts within the locked company.
            var ids=normalized.Select(x=>long.Parse(x.AccountId,Invariant)).Distinct().ToArray();
            var names=ids.Select((_,i)=>"@a"+i).ToArray();
            await using(var allowed=Command($"SELECT COUNT(*) FROM dbo.ChartAccounts WHERE {scope} AND Active=1 AND Postable=1 AND Id IN ({string.Join(",",names)})"))
            {
                for(int i=0;i<ids.Length;i++) allowed.Parameters.Add(names[i],SqlDbType.BigInt).Value=ids[i];
                if((int)(await allowed.ExecuteScalarAsync(ct))! !=ids.Length) return Results.BadRequest("INVALID_LEDGER");
            }
            var sql=id==0?
                "INSERT dbo.JournalDrafts(TenantId,CompanyId,PeriodId,BranchId,PostingDate,VoucherType,Memo,Total,RequestId,RequestHash) OUTPUT inserted.Id VALUES(@tenant,@company,@period,@branch,@date,@type,@memo,@total,@request,@hash)":
                $"UPDATE dbo.JournalDrafts SET PeriodId=@period,BranchId=@branch,PostingDate=@date,VoucherType=@type,Memo=@memo,Total=@total,Revision=Revision+1 OUTPUT inserted.Id WHERE {scope} AND Id=@id";
            await using(var write=Command(sql,("@id",SqlDbType.BigInt,id),("@period",SqlDbType.BigInt,period),("@branch",SqlDbType.BigInt,branch==0?DBNull.Value:branch),
                ("@date",SqlDbType.Date,date),("@type",SqlDbType.VarChar,input.VoucherType),("@memo",SqlDbType.NVarChar,memo),
                ("@total",SqlDbType.Decimal,debit),("@request",SqlDbType.UniqueIdentifier,requestId),("@hash",SqlDbType.Binary,hash)))
                id=(long)(await write.ExecuteScalarAsync(ct))!;
            if(old is not null)
            {
                await using var delete=Command($"DELETE dbo.JournalDraftLines WHERE {scope} AND JournalId=@id",("@id",SqlDbType.BigInt,id));
                await delete.ExecuteNonQueryAsync(ct);
            }
            // Bulk-copy all replacement lines in the same database transaction.
            using(var values=new DataTable())
            {
                values.Columns.Add("TenantId",typeof(long)); values.Columns.Add("CompanyId",typeof(long));
                values.Columns.Add("JournalId",typeof(long)); values.Columns.Add("LineIndex",typeof(int));
                values.Columns.Add("AccountId",typeof(long)); values.Columns.Add("Debit",typeof(decimal));
                values.Columns.Add("Credit",typeof(decimal));values.Columns.Add("Memo",typeof(string));
                for(int i=0;i<normalized.Count;i++)
                {
                    var row=normalized[i];
                    values.Rows.Add(tenant,company,id,i+1,long.Parse(row.AccountId,Invariant),decimal.Parse(row.Debit,Invariant),decimal.Parse(row.Credit,Invariant),row.Memo);
                }
                using var bulk=new SqlBulkCopy(conn,SqlBulkCopyOptions.CheckConstraints,tx){DestinationTableName="dbo.JournalDraftLines"};
                foreach(DataColumn col in values.Columns) bulk.ColumnMappings.Add(col.ColumnName,col.ColumnName);
                await bulk.WriteToServerAsync(values,ct);
            }
            await using(var integrity=Command($"SELECT 1 FROM dbo.JournalDraftLines WHERE {scope} AND JournalId=@id GROUP BY JournalId HAVING COUNT(*)=@count AND SUM(Debit)=@total AND SUM(Credit)=@total",
                ("@id",SqlDbType.BigInt,id),("@count",SqlDbType.Int,normalized.Count),("@total",SqlDbType.Decimal,debit)))
                if(await integrity.ExecuteScalarAsync(ct) is null) return Results.StatusCode(500);
            var saved=(await Detail(id))!;
            await using(var audit=Command("INSERT dbo.JournalDraftAudit(TenantId,CompanyId,JournalId,Actor,BeforeJson,AfterJson) VALUES(@tenant,@company,@id,@actor,@before,@after)",
                ("@id",SqlDbType.BigInt,id),("@actor",SqlDbType.NVarChar,actor!),("@before",SqlDbType.NVarChar,old is null?DBNull.Value:JsonSerializer.Serialize(old)),("@after",SqlDbType.NVarChar,JsonSerializer.Serialize(saved))))
                await audit.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
            return Results.Ok(saved);
        }
        catch(SqlException ex) when(ex.Number is 2601 or 2627){return Results.Conflict("DUPLICATE_REQUEST");}
        catch(SqlException){return Results.StatusCode(503);}
    }
}
