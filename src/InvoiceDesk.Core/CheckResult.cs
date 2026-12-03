namespace InvoiceDesk.Core;

// One of exactly three outcomes. Later, a C# 15 union can make the compiler check that every switch handles all three.
public abstract record CheckResult;
public sealed record Valid : CheckResult;
public sealed record NeedsReview(IReadOnlyList<string> Reasons) : CheckResult;
public sealed record Rejected(string Reason) : CheckResult;