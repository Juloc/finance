namespace Finance.Rates;

public sealed record RateStatus(bool Enabled, DateOnly? Oldest, DateOnly? Newest, DateTimeOffset? FetchedAt, bool Failing, IReadOnlyList<string> Missing);
public sealed record RateAnswer(string Currency, string? Rate, DateOnly? Day, bool Stale, bool Found);
