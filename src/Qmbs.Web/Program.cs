using System.Globalization;
using Qmbs.Desk;
using Qmbs.Web.Components;
using Qmbs.Web.Services;

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

var builder = WebApplication.CreateBuilder(args);
// Keep the local credential outside the web project and its publish output.
if (string.IsNullOrWhiteSpace(builder.Configuration["FRED_API_KEY"]) &&
    QmbsPaths.FindRoot(builder.Environment.ContentRootPath) is { } root)
{
    var path = Path.Combine(root, "data", "fred.key");
    if (File.Exists(path)) builder.Configuration["FRED_API_KEY"] = File.ReadAllText(path).Trim();
}

builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddSingleton(new DeskEngine());
builder.Services.AddSingleton(sp => QmbsPaths.Resolve(builder.Configuration, builder.Environment.ContentRootPath));
// One workspace per browser circuit: the deal being worked on and the last results, shared by every page.
builder.Services.AddScoped<Workspace>();
// Data imports and downloads run outside the browser circuit and survive page reloads; one at a time.
builder.Services.AddSingleton<DataJobs>();

var app = builder.Build();
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseAntiforgery();
app.MapStaticAssets();
app.MapGet("/frontend-guide.pdf", () => Results.File(
    Path.Combine(AppContext.BaseDirectory, "frontend-guide.pdf"), "application/pdf", enableRangeProcessing: true));
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
app.Run();
