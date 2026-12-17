using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using Microsoft.Data.SqlClient;
using System.Text;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddHealthChecks();
var db = builder.Configuration.GetConnectionString("Keifac");
var secret = builder.Configuration["Auth:SigningKey"];
var issuer = builder.Configuration["Auth:Issuer"];
var enabled = !string.IsNullOrWhiteSpace(db) && secret is { Length: >= 32 } && !string.IsNullOrWhiteSpace(issuer);
if (enabled)
{
    builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
    {
        options.MapInboundClaims = false;
        options.TokenValidationParameters = new()
        {
            ValidIssuer = issuer, ValidAudience = "keifac-directory",
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secret!)),
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            ValidateIssuerSigningKey = true, ValidateLifetime = true, ClockSkew = TimeSpan.FromSeconds(10)
        };
    });
    builder.Services.AddAuthorization();
}
var app = builder.Build();
app.MapHealthChecks("/health");
if (enabled)
{
    if (args.Contains("--init-directory"))
    {
        await using var connection = new SqlConnection(db);
        await connection.OpenAsync();
        await new SqlCommand(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Directory.sql")), connection).ExecuteNonQueryAsync();
        await new SqlCommand(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fiscal.sql")), connection).ExecuteNonQueryAsync();
        await new SqlCommand(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Accounts.sql")), connection).ExecuteNonQueryAsync();
        await new SqlCommand(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Journals.sql")), connection).ExecuteNonQueryAsync();
        await new SqlCommand(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "JournalWorkflow.sql")), connection).ExecuteNonQueryAsync();
        return;
    }
    app.UseAuthentication();
    app.UseAuthorization();
    var group = app.MapGroup("/api/v1/companies").RequireAuthorization(policy =>
        policy.RequireAuthenticatedUser().RequireClaim("role", "tenant_admin")
            .RequireAssertion(ctx => long.TryParse(ctx.User.FindFirst("tenant_id")?.Value, out var tenant) && tenant > 0));
    FiscalApi.Map(group, db!);
    AccountApi.Map(group, db!);
    // Unapproved posting policy: only an explicitly enabled Testing process on disposable tempdb.
    var exercise = app.Environment.IsEnvironment("Testing")
        && builder.Configuration.GetValue<bool>("Accounting:EnableJournalExercise")
        && new SqlConnectionStringBuilder(db!).InitialCatalog.Equals("tempdb",StringComparison.OrdinalIgnoreCase);
    JournalApi.Map(group, db!, exercise);
    foreach (var prefix in new[] { "", "/{companyId:long:min(1)}/branches" })
    {
        group.MapGet(prefix, (HttpContext ctx, string? q) => DirectoryApi.Run(db!, ctx, q, null));
        group.MapPost(prefix, (HttpContext ctx, DirectoryInput body) => DirectoryApi.Run(db!, ctx, null, body));
        group.MapPut(prefix + "/{id:long:min(1)}", (HttpContext ctx, DirectoryInput body) => DirectoryApi.Run(db!, ctx, null, body));
    }
}
app.Run();
