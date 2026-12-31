namespace TNC.Trading.Platform.Application.Features.MarketCategoryInstruments;

/// <summary>Limits retries to two additional attempts while the schedule, lease, environment and allowance remain valid.</summary>
internal sealed class MarketCategoryInstrumentRetryPolicy
{
    private const int MaximumRetries = 2;

    public TimeSpan GetBackoff(int retriesAlreadyUsed) => retriesAlreadyUsed switch
    {
        0 => TimeSpan.FromSeconds(2),
        1 => TimeSpan.FromSeconds(5),
        _ => TimeSpan.Zero
    };

    public bool CanRetry(
        MarketCategoryInstrumentFailure failure,
        int retriesAlreadyUsed,
        bool scheduleIsActive,
        bool requestAllowanceIsAvailable,
        bool leaseIsValid,
        bool appliedEnvironmentIsUnchanged) =>
        failure.IsRetryable
        && retriesAlreadyUsed >= 0
        && retriesAlreadyUsed < MaximumRetries
        && scheduleIsActive
        && requestAllowanceIsAvailable
        && leaseIsValid
        && appliedEnvironmentIsUnchanged
        && failure.Category is not (
            MarketCategoryInstrumentFailureCategory.AllowanceUnavailable
            or MarketCategoryInstrumentFailureCategory.AllowanceZero
            or MarketCategoryInstrumentFailureCategory.AllowanceExceeded
            or MarketCategoryInstrumentFailureCategory.AllowanceTooSmall
            or MarketCategoryInstrumentFailureCategory.ScheduleClosed
            or MarketCategoryInstrumentFailureCategory.UnsupportedEnvironment
            or MarketCategoryInstrumentFailureCategory.LeaseLost
            or MarketCategoryInstrumentFailureCategory.Cancelled
            or MarketCategoryInstrumentFailureCategory.Unauthorized
            or MarketCategoryInstrumentFailureCategory.Rejected);

    public static bool IsProviderTransient(MarketCategoryInstrumentFailure failure) =>
        failure.IsRetryable && failure.Category is (MarketCategoryInstrumentFailureCategory.Timeout
            or MarketCategoryInstrumentFailureCategory.Unavailable or MarketCategoryInstrumentFailureCategory.RateLimited);

    public (MarketCategoryInstrumentRequestState State, DateTimeOffset EligibleAtUtc, string Reason) GetRequestDisposition(
        MarketCategoryInstrumentFailure failure, int priorTransientFailures, DateTimeOffset now, DateTimeOffset windowEnd,
        DateTimeOffset nextOpening, bool hadFullWindow)
    {
        var reason = failure.Category.ToString();
        return failure.Category switch
        {
            MarketCategoryInstrumentFailureCategory.AllowanceUnavailable or MarketCategoryInstrumentFailureCategory.AllowanceZero =>
                (MarketCategoryInstrumentRequestState.WaitingForAllowance, now.AddSeconds(30), reason),
            MarketCategoryInstrumentFailureCategory.AllowanceExceeded =>
                (MarketCategoryInstrumentRequestState.WaitingForAllowance, nextOpening, reason),
            MarketCategoryInstrumentFailureCategory.ScheduleClosed when now >= windowEnd =>
                hadFullWindow ? (MarketCategoryInstrumentRequestState.Failed, now, "FullWindowExceeded")
                    : (MarketCategoryInstrumentRequestState.WaitingForWindow, nextOpening, "WindowClosed"),
            MarketCategoryInstrumentFailureCategory.UnsupportedEnvironment =>
                (MarketCategoryInstrumentRequestState.Queued, now.AddSeconds(30), reason),
            MarketCategoryInstrumentFailureCategory.LeaseLost or MarketCategoryInstrumentFailureCategory.ScheduleClosed =>
                (MarketCategoryInstrumentRequestState.Queued, now.AddSeconds(3), reason),
            _ when IsProviderTransient(failure) && priorTransientFailures is >= 0 and < MaximumRetries =>
                now + GetBackoff(priorTransientFailures) < windowEnd
                    ? (MarketCategoryInstrumentRequestState.Queued, now + GetBackoff(priorTransientFailures), reason)
                    : (MarketCategoryInstrumentRequestState.WaitingForWindow, nextOpening, reason),
            _ => (MarketCategoryInstrumentRequestState.Failed, now, reason)
        };
    }
}
