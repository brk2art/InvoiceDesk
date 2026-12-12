using InvoiceDesk.Ai;
using InvoiceDesk.Samples;
using InvoiceDesk.Web.Components;
using Microsoft.EntityFrameworkCore;
using InvoiceDesk.Web.Review;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Agents.AI.Workflows.Checkpointing;

var builder = WebApplication.CreateBuilder(args);

// The demo data, loaded once. Config "Samples" can point elsewhere (Docker later).
builder.Services.AddSingleton(DemoData.Load(builder.Configuration["Samples"] ?? Path.GetFullPath("samples")));

builder.Services.AddDbContextFactory<ReviewDb>(o => o.UseNpgsql(builder.Configuration.GetConnectionString("InvoiceDesk")));

// The review workflow: AI reads, C# checks, a person approves. Checkpoints are JSON files (PostgreSQL in part B).
builder.Services.AddSingleton(sp =>
{
    var extractor = new InvoiceExtractor(new OllamaSharp.OllamaApiClient(
        new HttpClient { BaseAddress = new Uri(builder.Configuration["Ollama"]!), Timeout = TimeSpan.FromMinutes(5) },
        builder.Configuration["Model"]!));
    var store = new FileSystemJsonCheckpointStore(
        new DirectoryInfo(Path.GetFullPath(builder.Configuration["Checkpoints"]!)));

    return new ReviewService(
        extractor,
        sp.GetRequiredService<DemoData>(),
        CheckpointManager.CreateJson(store),
        Path.GetFullPath(builder.Configuration["Samples"]!),
        sp.GetRequiredService<IDbContextFactory<ReviewDb>>());
});

// Add services to the container.
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

var app = builder.Build();

// Create the tables if they don't exist yet (a real app would use EF migrations)
await using (ReviewDb db = await app.Services.GetRequiredService<IDbContextFactory<ReviewDb>>().CreateDbContextAsync())
    await db.Database.EnsureCreatedAsync();

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseHttpsRedirection();

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();
