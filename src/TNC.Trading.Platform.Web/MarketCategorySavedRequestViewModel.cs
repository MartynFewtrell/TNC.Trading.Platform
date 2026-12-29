namespace TNC.Trading.Platform.Web;

internal sealed record MarketCategorySavedRequestViewModel(
    string State, string? SafeReason, DateTimeOffset? NextEligibleAtUtc, bool RetryEligible, long? RetryRequestId)
{
    public bool IsCollecting => State is "Queued" or "Running";
    public bool IsWaiting => State is "WaitingForWindow" or "WaitingForAllowance";
    public string Description => State switch
    {
        "Queued" => "Instrument collection is queued.",
        "Running" => "Collecting instruments.",
        "WaitingForWindow" => "Waiting for the trading window to open.",
        "WaitingForAllowance" when SafeReason is "AllowanceUnavailable" or "AllowanceZero" =>
            "Collection is paused. Check the daily request allowance in Configuration.",
        "WaitingForAllowance" => "Waiting for the daily request allowance to refresh.",
        "Failed" => "Instrument collection failed.",
        "Succeeded" => "Instrument collection completed.",
        "Removed" => "The category is no longer available for collection.",
        _ => "Instrument collection status is unavailable."
    };

    public string? FailureDetail => State == "Failed" ? SafeReason switch
    {
        "AllowanceTooSmall" => "The collection needs more than the configured daily allowance.",
        "FullWindowExceeded" => "Collection could not finish within a full trading window.",
        "InvalidCollection" or "IncompleteCollection" => "The provider did not return a valid complete result.",
        "RateLimited" => "The provider request limit was reached.",
        "Timeout" or "Unavailable" => "The collection service could not complete the request.",
        _ => null
    } : null;
}
