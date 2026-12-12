using Microsoft.EntityFrameworkCore;

namespace InvoiceDesk.Web.Review;

// Two tables: the current status of each invoice, and an append-only audit trail
public sealed class ReviewDb(DbContextOptions<ReviewDb> options) : DbContext(options)
{
    public DbSet<InvoiceReview> Reviews => Set<InvoiceReview>();
    public DbSet<ReviewEvent> Events => Set<ReviewEvent>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<InvoiceReview>().HasKey(r => r.CaseId);
        model.Entity<InvoiceReview>().Property(r => r.Stage).HasConversion<string>();   // readable in the database
        model.Entity<ReviewEvent>().Property(e => e.Stage).HasConversion<string>();
    }
}

public sealed class InvoiceReview
{
    public required string CaseId { get; set; }
    public Stage Stage { get; set; }
    public List<string> Reasons { get; set; } = [];   // PostgreSQL text[]
    public string? SessionId { get; set; }            // which checkpoint session belongs to this invoice
    public string? Outcome { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class ReviewEvent
{
    public long Id { get; set; }
    public required string CaseId { get; set; }
    public DateTimeOffset At { get; set; }
    public Stage Stage { get; set; }
    public required string Actor { get; set; }        // system, rules or person
    public string? Note { get; set; }
}