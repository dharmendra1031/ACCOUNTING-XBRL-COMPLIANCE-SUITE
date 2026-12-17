using Microsoft.Data.SqlClient;
using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

record JournalWorkflowCommand(string? Version,string? Reason);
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

    public static void Map(RouteGroupBuilder group,string db,bool exercise)
    {
        const string path="/{companyId:long:min(1)}/journals";
        group.MapGet(path,(Func<HttpContext,Task<IResult>>)(ctx=>Execute(db,ctx)));
        group.MapGet(path+"/{id:long:min(1)}",(Func<HttpContext,Task<IResult>>)(ctx=>Execute(db,ctx)));
        group.MapGet(path+"/{id:long:min(1)}/audit",(Func<HttpContext,Task<IResult>>)(ctx=>Execute(db,ctx,auditHistory:true)));
        group.MapPost(path,(HttpContext ctx,JournalInput body)=>Execute(db,ctx,body));
        group.MapPut(path+"/{id:long:min(1)}",(HttpContext ctx,JournalInput body)=>Execute(db,ctx,body));
        if(exercise)
        {
            group.MapGet(path+"/{id:long:min(1)}/workflow",(Func<HttpContext,Task<IResult>>)(ctx=>Execute(db,ctx,workflow:"inspect")));
            group.MapGet(path+"/{id:long:min(1)}/exercise-posted",(Func<HttpContext,Task<IResult>>)(ctx=>Execute(db,ctx,workflow:"ledger")));
            foreach(var action in new[]{"submit","approve","reject","post"})
                group.MapPost(path+"/{id:long:min(1)}/"+action,(HttpContext ctx,JournalWorkflowCommand body)=>Execute(db,ctx,workflow:action,command:body));
        }
    }

    static async Task<IResult> Execute(string db,HttpContext ctx,JournalInput? input=null,bool auditHistory=false,string? workflow=null,JournalWorkflowCommand? command=null)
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
            var hint=input is null && (workflow is null or "inspect" or "ledger") ? "WITH (HOLDLOCK)" : "WITH (UPDLOCK,HOLDLOCK)";
            if(!await Exists($"SELECT 1 FROM dbo.DirectoryRecords {hint} WHERE TenantId=@tenant AND Id=@company AND CompanyId IS NULL"))
                return Results.NotFound();

            async Task<List<JournalSummary>> Headers(long filter=0)
            {
                await using var cmd=Command($"SELECT Id,CompanyId,PeriodId,BranchId,PostingDate,VoucherType,Memo,Total,Revision,WorkflowState,ExerciseNumber FROM dbo.JournalDrafts WHERE {scope} AND (@id=0 OR Id=@id) ORDER BY PostingDate DESC,Id DESC",("@id",SqlDbType.BigInt,filter));
                await using var reader=await cmd.ExecuteReaderAsync(ct);
                var result=new List<JournalSummary>();
                while(await reader.ReadAsync(ct)) result.Add(new(reader.GetInt64(0).ToString(),reader.GetInt64(1).ToString(),
                    reader.GetInt64(2).ToString(),reader.IsDBNull(3)?null:reader.GetInt64(3).ToString(),
                    reader.GetDateTime(4).ToString("yyyy-MM-dd",Invariant),reader.GetString(5),reader.GetString(6),
                    Money(reader.GetDecimal(7)),reader.GetInt64(8).ToString(),reader.GetString(9),reader.IsDBNull(10)?null:reader.GetInt64(10).ToString()));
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
            if(workflow is not null)
            {
                if(id==0) return Results.NotFound();
                var journal=await Detail(id);
                if(journal is null) return Results.NotFound();
                var header=journal.Header;
                const string policy="exercise-manual-kwd-v1";
                string? submitter,approver;byte[]? previousHash;long? approvedVersion;
                await using(var cmd=Command($"SELECT SubmittedBy,ApprovedBy,WorkflowHash,ApprovedVersion FROM dbo.JournalDrafts WHERE {scope} AND Id=@id",("@id",SqlDbType.BigInt,id)))
                await using(var reader=await cmd.ExecuteReaderAsync(ct))
                {
                    if(!await reader.ReadAsync(ct)) return Results.NotFound();
                    submitter=reader.IsDBNull(0)?null:reader.GetString(0);
                    approver=reader.IsDBNull(1)?null:reader.GetString(1);
                    previousHash=reader.IsDBNull(2)?null:(byte[])reader.GetValue(2);
                    approvedVersion=reader.IsDBNull(3)?null:reader.GetInt64(3);
                }
                bool manual=header.VoucherType=="Journal"&&header.BranchId is null;
                bool grant(string action) => manual && !string.IsNullOrWhiteSpace(actor)&&actor.Length<=200&&
                    ctx.User.FindAll("journal_company").Any(c=>c.Value==company.ToString(Invariant))&&
                    ctx.User.FindAll("journal_action").Any(c=>c.Value==action)&&
                    decimal.TryParse(ctx.User.FindFirst("journal_limit")?.Value,NumberStyles.AllowDecimalPoint,Invariant,out var limit)&&
                    limit>=decimal.Parse(header.Total,Invariant);
                bool maker=actor==submitter || (actor is not null&&await Exists($"SELECT 1 FROM dbo.JournalDraftAudit WHERE {scope} AND JournalId=@id AND Actor COLLATE Latin1_General_100_BIN2=@actor",
                    ("@id",SqlDbType.BigInt,id),("@actor",SqlDbType.NVarChar,actor)));
                bool independent=!maker;
                var allowed=new List<string>();
                if(header.Status=="Draft"&&grant("submit"))allowed.Add("submit");
                if(header.Status=="PendingApproval"&&independent&&grant("approve"))allowed.Add("approve");
                if(header.Status is ("PendingApproval" or "Approved")&&independent&&grant("reject"))allowed.Add("reject");
                if(header.Status=="Approved"&&independent&&actor!=approver&&grant("post"))allowed.Add("post");
                if(workflow=="ledger")
                {
                    if(!grant("post"))return Results.Forbid();
                    if(header.Status!="Posted")return Results.NotFound();
                    string postedNumber, total; string yearId;
                    await using(var query=Command($"SELECT VoucherNumber,Total,FiscalYearId FROM dbo.ExercisePostedJournals WHERE {scope} AND JournalId=@id",("@id",SqlDbType.BigInt,id)))
                    await using(var reader=await query.ExecuteReaderAsync(ct))
                    {
                        if(!await reader.ReadAsync(ct))return Results.NotFound();
                        postedNumber=reader.GetInt64(0).ToString();total=Money(reader.GetDecimal(1));yearId=reader.GetInt64(2).ToString();
                    }
                    var lines=new List<JournalLine>();
                    await using(var query=Command($"SELECT AccountId,Debit,Credit,Memo FROM dbo.ExercisePostedLines WHERE {scope} AND JournalId=@id ORDER BY LineIndex",("@id",SqlDbType.BigInt,id)))
                    await using(var reader=await query.ExecuteReaderAsync(ct))
                        while(await reader.ReadAsync(ct))lines.Add(new(reader.GetInt64(0).ToString(),Money(reader.GetDecimal(1)),Money(reader.GetDecimal(2)),reader.GetString(3)));
                    await tx.CommitAsync(ct);
                    return Results.Ok(new {journalId=header.Id,number=postedNumber,total,fiscalYearId=yearId,lines,policy});
                }
                if(workflow=="inspect")
                {
                    var decisions=new List<object>();
                    await using(var cmd=Command($"SELECT Action,Actor,Reason,FromVersion,ToVersion,PolicyVersion,ChangedAt FROM dbo.ExerciseJournalDecisions WHERE {scope} AND JournalId=@id ORDER BY Id",("@id",SqlDbType.BigInt,id)))
                    await using(var reader=await cmd.ExecuteReaderAsync(ct))
                        while(await reader.ReadAsync(ct)) decisions.Add(new {action=reader.GetString(0),actor=reader.GetString(1),reason=reader.GetString(2),
                            fromVersion=reader.GetInt64(3).ToString(),toVersion=reader.GetInt64(4).ToString(),policy=reader.GetString(5),
                            changedAt=DateTime.SpecifyKind(reader.GetDateTime(6),DateTimeKind.Utc)});
                    await tx.CommitAsync(ct);
                    return Results.Ok(new {allowedActions=allowed,decisions,policy});
                }
                if(!grant(workflow)) return Results.Forbid();
                if(workflow!="submit"&&(!independent||(workflow=="post"&&actor==approver))) return Results.Forbid();
                if(command is null || string.IsNullOrWhiteSpace(command.Reason)||command.Reason.Trim().Length>500)
                    return Results.BadRequest("REASON_REQUIRED");
                // Same manual journal identity: an already committed post can only replay its approved or posted version.
                if(workflow=="post"&&header.Status=="Posted")
                {
                    if(command.Version!=approvedVersion?.ToString(Invariant)&&command.Version!=header.Version)
                        return Results.Conflict("STALE_VERSION");
                    await tx.CommitAsync(ct);
                    return Results.Ok(journal);
                }
                if(!allowed.Contains(workflow)) return Results.Conflict("INVALID_STATE");
                if(command.Version!=header.Version) return Results.Conflict("STALE_VERSION");
                long version=long.Parse(header.Version,Invariant);
                long year=0;byte[]? snapshot=previousHash;
                if(workflow!="reject")
                {
                    // Bind approval to master revisions as well as exact draft content. Any changed master requires a fresh review.
                    long periodRevision=0;
                    await using(var cmd=Command($"SELECT FiscalYearId,Revision FROM dbo.FiscalPeriods WHERE {scope} AND Id=@period AND State='Open' AND StartDate<=@date AND EndDate>=@date",
                        ("@period",SqlDbType.BigInt,long.Parse(header.PeriodId,Invariant)),("@date",SqlDbType.Date,DateTime.ParseExact(header.PostingDate,"yyyy-MM-dd",Invariant))))
                    await using(var reader=await cmd.ExecuteReaderAsync(ct))
                    {
                        if(!await reader.ReadAsync(ct))return Results.Conflict("PERIOD_NOT_OPEN_OR_DATE");
                        year=reader.GetInt64(0);periodRevision=reader.GetInt64(1);
                    }
                    var accVersions=new List<string>();
                    await using(var cmd=Command($"SELECT DISTINCT a.Id,a.Revision FROM dbo.JournalDraftLines l JOIN dbo.ChartAccounts a ON a.TenantId=l.TenantId AND a.CompanyId=l.CompanyId AND a.Id=l.AccountId WHERE l.TenantId=@tenant AND l.CompanyId=@company AND l.JournalId=@id AND a.Active=1 AND a.Postable=1 AND a.ControlAccount=0 ORDER BY a.Id",("@id",SqlDbType.BigInt,id)))
                    await using(var reader=await cmd.ExecuteReaderAsync(ct))
                        while(await reader.ReadAsync(ct))accVersions.Add(reader.GetInt64(0).ToString()+":"+reader.GetInt64(1).ToString());
                    if(accVersions.Count!=journal.Lines.Select(x=>x.AccountId).Distinct().Count())return Results.Conflict("LEDGER_POLICY_OR_MASTER_CHANGED");
                    decimal snapshotDebit=0,snapshotCredit=0;
                    foreach(var line in journal.Lines)
                    {
                        if(!Amount(line.Debit,out var dr)||!Amount(line.Credit,out var cr)||!((dr>0&&cr==0)||(cr>0&&dr==0)))return Results.Conflict("INVALID_LINE");
                        snapshotDebit+=dr;snapshotCredit+=cr;
                    }
                    if(journal.Lines.Count is <2 or >500||snapshotDebit<=0||snapshotDebit!=snapshotCredit||snapshotDebit!=decimal.Parse(header.Total,Invariant))return Results.Conflict("UNBALANCED");
                    snapshot=SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new {policy,tenant,company,id,header.PeriodId,header.PostingDate,header.VoucherType,header.Memo,header.Total,year,periodRevision,accVersions,journal.Lines}));
                    if(workflow!="submit"&&(previousHash is null||!CryptographicOperations.FixedTimeEquals(previousHash,snapshot)))
                        return Results.Conflict("APPROVED_CONTENT_CHANGED");
                }
                string next=workflow switch {"submit"=>"PendingApproval","approve"=>"Approved","reject"=>"ChangesRequested",_=>"Posted"};
                long? number=null;
                if(workflow=="post")
                {
                    // The common company lock serializes the series and calendar/master changes.
                    await using(var series=Command($"UPDATE dbo.ExerciseVoucherSeries SET LastNumber=LastNumber+1 OUTPUT inserted.LastNumber WHERE {scope} AND FiscalYearId=@year",("@year",SqlDbType.BigInt,year)))
                        number=(long?)await series.ExecuteScalarAsync(ct);
                    if(number is null)
                    {
                        await using var create=Command("INSERT dbo.ExerciseVoucherSeries(TenantId,CompanyId,FiscalYearId,LastNumber) VALUES(@tenant,@company,@year,1)",("@year",SqlDbType.BigInt,year));
                        await create.ExecuteNonQueryAsync(ct);number=1;
                    }
                    await using(var posted=Command("INSERT dbo.ExercisePostedJournals(TenantId,CompanyId,JournalId,FiscalYearId,PeriodId,PostingDate,VoucherNumber,Total,PayloadHash,PolicyVersion,PostedBy,ApprovedBy) SELECT TenantId,CompanyId,Id,@year,PeriodId,PostingDate,@number,Total,@hash,@policy,@actor,@approver FROM dbo.JournalDrafts WHERE TenantId=@tenant AND CompanyId=@company AND Id=@id",
                        ("@year",SqlDbType.BigInt,year),("@number",SqlDbType.BigInt,number.Value),("@hash",SqlDbType.Binary,snapshot!),("@policy",SqlDbType.VarChar,policy),
                        ("@actor",SqlDbType.NVarChar,actor!),("@approver",SqlDbType.NVarChar,approver!),("@id",SqlDbType.BigInt,id)))
                        if(await posted.ExecuteNonQueryAsync(ct)!=1)return Results.StatusCode(500);
                    await using(var lines=Command($"INSERT dbo.ExercisePostedLines(TenantId,CompanyId,JournalId,LineIndex,AccountId,Debit,Credit,Memo) SELECT TenantId,CompanyId,JournalId,LineIndex,AccountId,Debit,Credit,Memo FROM dbo.JournalDraftLines WHERE {scope} AND JournalId=@id",("@id",SqlDbType.BigInt,id)))
                        if(await lines.ExecuteNonQueryAsync(ct)!=journal.Lines.Count)return Results.StatusCode(500);
                    await using(var check=Command($"SELECT 1 FROM dbo.ExercisePostedLines WHERE {scope} AND JournalId=@id GROUP BY JournalId HAVING COUNT(*)=@count AND SUM(Debit)=@total AND SUM(Credit)=@total",
                        ("@id",SqlDbType.BigInt,id),("@count",SqlDbType.Int,journal.Lines.Count),("@total",SqlDbType.Decimal,decimal.Parse(header.Total,Invariant))))
                        if(await check.ExecuteScalarAsync(ct) is null)return Results.StatusCode(500);
                }
                await using(var update=Command($"UPDATE dbo.JournalDrafts SET WorkflowState=@next,Revision=Revision+1,SubmittedBy=CASE WHEN @action='submit' THEN @actor ELSE SubmittedBy END,ApprovedBy=CASE WHEN @action='approve' THEN @actor WHEN @action='reject' THEN NULL ELSE ApprovedBy END,WorkflowHash=@hash,ApprovedVersion=CASE WHEN @action='approve' THEN Revision+1 WHEN @action='reject' THEN NULL ELSE ApprovedVersion END,ExerciseNumber=@number WHERE {scope} AND Id=@id",
                    ("@next",SqlDbType.VarChar,next),("@action",SqlDbType.VarChar,workflow),("@actor",SqlDbType.NVarChar,actor!),
                    ("@hash",SqlDbType.Binary,snapshot is null?DBNull.Value:snapshot),("@number",SqlDbType.BigInt,number is null?DBNull.Value:number.Value),("@id",SqlDbType.BigInt,id)))
                    await update.ExecuteNonQueryAsync(ct);
                await using(var audit=Command("INSERT dbo.ExerciseJournalDecisions(TenantId,CompanyId,JournalId,Action,Actor,Reason,FromVersion,ToVersion,PayloadHash,PolicyVersion) VALUES(@tenant,@company,@id,@action,@actor,@reason,@version,@next,@hash,@policy)",
                    ("@id",SqlDbType.BigInt,id),("@action",SqlDbType.VarChar,workflow),("@actor",SqlDbType.NVarChar,actor!),("@reason",SqlDbType.NVarChar,command.Reason.Trim()),
                    ("@version",SqlDbType.BigInt,version),("@next",SqlDbType.BigInt,version+1),("@hash",SqlDbType.Binary,snapshot is null?DBNull.Value:snapshot),("@policy",SqlDbType.VarChar,policy)))
                    await audit.ExecuteNonQueryAsync(ct);
                var result=await Detail(id);
                await tx.CommitAsync(ct);
                return Results.Ok(result);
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
            if(old is not null&&old.Header.Status is not ("Draft" or "ChangesRequested")) return Results.Conflict("INVALID_STATE");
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
                $"DECLARE @updated TABLE(Id bigint); UPDATE dbo.JournalDrafts SET PeriodId=@period,BranchId=@branch,PostingDate=@date,VoucherType=@type,Memo=@memo,Total=@total,Revision=Revision+1,WorkflowState='Draft',SubmittedBy=NULL,ApprovedBy=NULL,WorkflowHash=NULL,ApprovedVersion=NULL OUTPUT inserted.Id INTO @updated WHERE {scope} AND Id=@id; SELECT Id FROM @updated";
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
