using Microsoft.Data.SqlClient;
using System.Data;

record DirectoryInput(string? Code, string? NameEn, string? NameAr, string? Address, long Revision = 0);

static class DirectoryApi
{
    public static async Task<IResult> Run(string db, HttpContext ctx, string? q, DirectoryInput? input)
    {
        ctx.Response.Headers.CacheControl = "no-store";
        var tenant = long.Parse(ctx.User.FindFirst("tenant_id")!.Value);
        long.TryParse(ctx.Request.RouteValues["companyId"]?.ToString(), out var parent);
        long.TryParse(ctx.Request.RouteValues["id"]?.ToString(), out var id);
        var cancel = ctx.RequestAborted;
        if (q?.Length > 200 || (input is null && !HttpMethods.IsGet(ctx.Request.Method))) return Results.BadRequest();
        await using var connection = new SqlConnection(db);
        await using var cmd = connection.CreateCommand();
        cmd.Parameters.Add("@tenant", SqlDbType.BigInt).Value = tenant;
        cmd.Parameters.Add("@parent", SqlDbType.BigInt).Value = parent == 0 ? DBNull.Value : parent;
        var scope = "TenantId=@tenant AND " + (parent == 0 ? "CompanyId IS NULL" : "CompanyId=@parent");
        const string fields = "Id,CompanyId,Code,NameEn,NameAr,Address,Revision,Jurisdiction,Currency";
        if (input is null)
        {
            cmd.Parameters.Add("@q", SqlDbType.NVarChar, 200).Value = q?.Trim() ?? "";
            cmd.CommandText = $"SELECT {fields} FROM dbo.DirectoryRecords WHERE {scope} AND (@q=N'' OR CHARINDEX(@q,Code)>0 OR CHARINDEX(@q,NameEn)>0 OR CHARINDEX(@q,NameAr)>0) ORDER BY Id";
        }
        else
        {
            string code = input.Code?.Trim() ?? "", en = input.NameEn?.Trim() ?? "",
                ar = input.NameAr?.Trim() ?? "", address = input.Address?.Trim() ?? "";
            int limit = parent == 0 ? 200 : 160;
            if (code.Length == 0 || code.Length > (parent == 0 ? 60 : 40) || en.Length + ar.Length == 0 ||
                en.Length > limit || ar.Length > limit || address.Length > 500) return Results.BadRequest();
            cmd.Parameters.Add("@code", SqlDbType.NVarChar, 60).Value = code;
            cmd.Parameters.Add("@en", SqlDbType.NVarChar, 200).Value = en;
            cmd.Parameters.Add("@ar", SqlDbType.NVarChar, 200).Value = ar;
            cmd.Parameters.Add("@address", SqlDbType.NVarChar, 500).Value = address;
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
            cmd.Parameters.Add("@revision", SqlDbType.BigInt).Value = input.Revision;
            var output = "OUTPUT inserted." + fields.Replace(",", ",inserted.");
            cmd.CommandText = id == 0
                ? $"INSERT dbo.DirectoryRecords(TenantId,CompanyId,Code,NameEn,NameAr,Address) {output} VALUES(@tenant,@parent,@code,@en,@ar,@address)"
                : $"UPDATE dbo.DirectoryRecords SET Code=@code,NameEn=@en,NameAr=@ar,Address=@address,Revision=Revision+1,ChangedAt=SYSUTCDATETIME() {output} WHERE {scope} AND Id=@id AND Revision=@revision";
        }
        try
        {
            await connection.OpenAsync(cancel);
            if (parent != 0)
            {
                await using var check = new SqlCommand("SELECT 1 FROM dbo.DirectoryRecords WHERE TenantId=@tenant AND Id=@parent AND CompanyId IS NULL", connection);
                check.Parameters.AddWithValue("@tenant", tenant);
                check.Parameters.AddWithValue("@parent", parent);
                if (await check.ExecuteScalarAsync(cancel) is null) return Results.NotFound();
            }
            await using var reader = await cmd.ExecuteReaderAsync(cancel);
            var rows = new List<object>();
            while (await reader.ReadAsync(cancel))
                rows.Add(new { id = reader.GetInt64(0).ToString(), parent = reader.GetValue(1).ToString(),
                    code = reader.GetString(2), nameEn = reader.GetString(3), nameAr = reader.GetString(4),
                    address = reader.GetString(5), revision = reader.GetInt64(6),
                    jurisdiction = reader.GetString(7), currency = reader.GetString(8) });
            if (input is null) return Results.Ok(rows);
            return rows.Count == 0 ? Results.Conflict("stale") : Results.Ok(rows[0]);
        }
        catch (SqlException ex) when (ex.Number is 2601 or 2627) { return Results.Conflict("duplicate"); }
        catch (SqlException) { return Results.StatusCode(503); }
    }
}
