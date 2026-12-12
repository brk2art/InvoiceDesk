using System.Diagnostics;
using InvoiceDesk.Ai;
using InvoiceDesk.Core;
using InvoiceDesk.Samples;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Agents.AI.Workflows.Checkpointing;
using Microsoft.EntityFrameworkCore;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace InvoiceDesk.Web.Review;

public enum Stage { NotStarted, Reading, Waiting, ApprovedAutomatically, Rejected, ApprovedByPerson, SentBack, Failed }

public sealed record InvoiceStatus(Stage Stage, IReadOnlyList<string> Reasons, string? SessionId = null, string? Outcome = null);

// Runs the step 7 workflow for the UI. Status and audit trail live in PostgreSQL; checkpoints in JSON files.
public sealed class ReviewService(
    InvoiceExtractor extractor, DemoData demo, CheckpointManager checkpoints, string samplesFolder,
    IDbContextFactory<ReviewDb> dbFactory)
{
    private readonly SemaphoreSlim _oneAtATime = new(1, 1);   // one GPU, one workflow at a time

    public async Task<Dictionary<string, InvoiceStatus>> AllAsync()
    {
        await using ReviewDb db = await dbFactory.CreateDbContextAsync();
        return await db.Reviews.ToDictionaryAsync(r => r.CaseId, r => new InvoiceStatus(r.Stage, r.Reasons, r.SessionId, r.Outcome));
    }

    public async Task<List<ReviewEvent>> HistoryAsync(int take)
    {
        await using ReviewDb db = await dbFactory.CreateDbContextAsync();
        return await db.Events.OrderByDescending(e => e.Id).Take(take).ToListAsync();
    }

    public async Task ProcessAsync(string caseId)
    {
        await _oneAtATime.WaitAsync();
        string sessionId = $"{caseId}-{DateTime.UtcNow:yyyyMMddHHmmss}";   // a fresh session each time
        try
        {
            await SaveAsync(caseId, Stage.Reading, [], sessionId, null, "system");

            string text = ReadPdf(Path.Combine(samplesFolder, $"{caseId}.pdf"));
            await using StreamingRun run = await InProcessExecution.RunStreamingAsync(BuildWorkflow(), text, checkpoints, sessionId: sessionId);
            await foreach (WorkflowEvent evt in run.WatchStreamAsync(blockOnPendingRequest: false))
            {
                switch (evt)
                {
                    case RequestInfoEvent request when request.Request.TryGetDataAs(out ReviewRequest? review):
                        await SaveAsync(caseId, Stage.Waiting, review!.Reasons, sessionId, null, "rules");
                        break;
                    case WorkflowOutputEvent { Data: Outcome outcome }:
                        await SaveAsync(caseId, outcome.Stage, outcome.Reasons, sessionId, outcome.Text, "rules");
                        break;
                }
            }
        }
        catch (Exception e)
        {
            await SaveAsync(caseId, Stage.Failed, [e.Message], sessionId, null, "system");
        }
        finally
        {
            _oneAtATime.Release();
        }
    }

    public async Task AnswerAsync(string caseId, bool approved)
    {
        await _oneAtATime.WaitAsync();
        InvoiceStatus? before = null;
        try
        {
            before = (await AllAsync()).GetValueOrDefault(caseId);
            CheckpointInfo? saved = before?.SessionId is null ? null : await checkpoints.GetLatestCheckpointAsync(before.SessionId);
            if (before is null || saved is null)
            {
                await SaveAsync(caseId, Stage.Failed, before?.Reasons ?? [], before?.SessionId, "no saved checkpoint", "system");
                return;
            }

            await using StreamingRun run = await InProcessExecution.ResumeStreamingAsync(BuildWorkflow(), saved, checkpoints);
            await foreach (WorkflowEvent evt in run.WatchStreamAsync())
            {
                switch (evt)
                {
                    case RequestInfoEvent request:   // the open question comes back: answer it
                        await run.SendResponseAsync(request.Request.CreateResponse(approved));
                        break;
                    case WorkflowOutputEvent { Data: Outcome outcome }:
                        await SaveAsync(caseId, outcome.Stage, before.Reasons, before.SessionId, outcome.Text, "person");
                        return;
                }
            }
        }
        catch (Exception e)
        {
            await SaveAsync(caseId, Stage.Failed, before?.Reasons ?? [], before?.SessionId, e.Message, "system");
        }
        finally
        {
            _oneAtATime.Release();
        }
    }

    // One write = the current status (updated) + one audit event (appended, never changed)
    private async Task SaveAsync(string caseId, Stage stage, IReadOnlyList<string> reasons, string? sessionId, string? outcome, string actor)
    {
        await using ReviewDb db = await dbFactory.CreateDbContextAsync();
        InvoiceReview? row = await db.Reviews.FindAsync(caseId);
        if (row is null)
            db.Reviews.Add(row = new InvoiceReview { CaseId = caseId });

        row.Stage = stage;
        row.Reasons = [.. reasons];
        row.SessionId = sessionId;
        row.Outcome = outcome;
        row.UpdatedAt = DateTimeOffset.UtcNow;

        db.Events.Add(new ReviewEvent
        {
            CaseId = caseId,
            At = row.UpdatedAt,
            Stage = stage,
            Actor = actor,
            Note = outcome ?? string.Join(" · ", reasons),
        });
        await db.SaveChangesAsync();
    }

    private Workflow BuildWorkflow()
    {
        var extract = new ExtractExecutor(extractor);
        var check = new CheckExecutor(demo.Data);
        var approval = RequestPort.Create<ReviewRequest, bool>("HumanApproval");
        var decide = new DecideExecutor();

        return new WorkflowBuilder(extract)
            .AddEdge(extract, check)
            .AddEdge(check, approval)
            .AddEdge(approval, decide)
            .WithOutputFrom(check, decide)
            .Build();
    }

    private static string ReadPdf(string path)
    {
        using PdfDocument pdf = PdfDocument.Open(path);
        return string.Join("\n", pdf.GetPages().Select(page => ContentOrderTextExtractor.GetText(page)));
    }
}

// Messages between the steps, and the typed outcome
public sealed record Reading(Invoice? Invoice, string? Error);
public sealed record ReviewRequest(string InvoiceNumber, IReadOnlyList<string> Reasons);
public sealed record Outcome(Stage Stage, string Text, IReadOnlyList<string> Reasons);

// Step 1 — AI: read the invoice text into a C# object
internal sealed class ExtractExecutor(InvoiceExtractor extractor) : Executor<string, Reading>("Extract")
{
    public override async ValueTask<Reading> HandleAsync(string text, IWorkflowContext context, CancellationToken cancellationToken = default)
    {
        Extraction extraction = await extractor.ExtractAsync(text);
        return extraction switch
        {
            Invoice invoice => new Reading(invoice, null),
            ExtractionFailed failed => new Reading(null, failed.ToString()),
            null => throw new UnreachableException(),
        };
    }
}

// Step 2 — C#: the rules decide. Valid or Rejected → done. NeedsReview → ask a person.
[SendsMessage(typeof(ReviewRequest))]
[YieldsOutput(typeof(Outcome))]
internal sealed partial class CheckExecutor(MasterData data) : Executor<Reading>("Check")
{
    public override async ValueTask HandleAsync(Reading reading, IWorkflowContext context, CancellationToken cancellationToken = default)
    {
        if (reading.Invoice is not Invoice invoice)
        {
            await context.SendMessageAsync(new ReviewRequest("?", [$"could not read the invoice: {reading.Error}"]), cancellationToken: cancellationToken);
            return;
        }

        switch (InvoiceMatching.Match(invoice, data).Result)
        {
            case Valid:
                await context.YieldOutputAsync(new Outcome(Stage.ApprovedAutomatically, $"{invoice.Number}: all rules passed", []), cancellationToken);
                break;
            case Rejected rejected:
                await context.YieldOutputAsync(new Outcome(Stage.Rejected, $"{invoice.Number}: rejected by the rules", [rejected.Reason]), cancellationToken);
                break;
            case NeedsReview review:
                await context.SendMessageAsync(new ReviewRequest(invoice.Number, review.Reasons), cancellationToken: cancellationToken);
                break;
        }
    }
}

// Step 3 — the person's answer becomes the outcome
[YieldsOutput(typeof(Outcome))]
internal sealed partial class DecideExecutor() : Executor<bool>("Decide")
{
    public override async ValueTask HandleAsync(bool approved, IWorkflowContext context, CancellationToken cancellationToken = default) =>
        await context.YieldOutputAsync(
            approved ? new Outcome(Stage.ApprovedByPerson, "approved by a person", [])
                     : new Outcome(Stage.SentBack, "sent back by a person", []),
            cancellationToken);
}