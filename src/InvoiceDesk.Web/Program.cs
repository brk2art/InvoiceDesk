using InvoiceDesk.Web.Components;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Agents.AI.Workflows.Checkpointing;

var builder = WebApplication.CreateBuilder(args);

// The demo data, loaded once. Config "Samples" can point elsewhere (Docker later).
builder.Services.AddSingleton(InvoiceDesk.Samples.DemoData.Load(builder.Configuration["Samples"] ?? Path.GetFullPath("samples")));

// The review workflow: AI reads, C# checks, a person approves. Checkpoints are JSON files (PostgreSQL in part B).
builder.Services.AddSingleton(sp =>
{
    var extractor = new InvoiceDesk.Ai.InvoiceExtractor(new OllamaSharp.OllamaApiClient(
        new HttpClient { BaseAddress = new Uri(builder.Configuration["Ollama"]!), Timeout = TimeSpan.FromMinutes(5) },
        builder.Configuration["Model"]!));
    var store = new FileSystemJsonCheckpointStore(
        new DirectoryInfo(Path.GetFullPath(builder.Configuration["Checkpoints"]!)));

    return new InvoiceDesk.Web.Review.ReviewService(
        extractor,
        sp.GetRequiredService<InvoiceDesk.Samples.DemoData>(),
        CheckpointManager.CreateJson(store),
        Path.GetFullPath(builder.Configuration["Samples"]!));
});

// Add services to the container.
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

var app = builder.Build();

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
