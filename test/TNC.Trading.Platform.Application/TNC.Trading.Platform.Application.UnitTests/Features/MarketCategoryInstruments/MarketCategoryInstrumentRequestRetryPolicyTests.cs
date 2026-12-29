namespace TNC.Trading.Platform.Application.UnitTests.Features.MarketCategoryInstruments;

using TNC.Trading.Platform.Application.Features.MarketCategoryInstruments;

public sealed class MarketCategoryInstrumentRequestRetryPolicyTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 25, 12, 0, 0, TimeSpan.Zero);
    private readonly MarketCategoryInstrumentRetryPolicy policy = new();

    [Theory]
    [InlineData("AllowanceUnavailable", "WaitingForAllowance", 30)]
    [InlineData("AllowanceZero", "WaitingForAllowance", 30)]
    [InlineData("AllowanceExceeded", "WaitingForAllowance", 86400)]
    [InlineData("AllowanceTooSmall", "Failed", 0)]
    [InlineData("InvalidCollection", "Failed", 0)]
    public void GetRequestDisposition_ShouldSeparateAdmissionAndTerminalReasons(string cause, string state, int seconds)
    {
        var result = policy.GetRequestDisposition(new(Enum.Parse<MarketCategoryInstrumentFailureCategory>(cause), false),
            1, Now, Now.AddMinutes(1), Now.AddDays(1), false);
        Assert.Equal(state, result.State.ToString());
        Assert.Equal(cause, result.Reason);
        Assert.Equal(Now.AddSeconds(seconds), result.EligibleAtUtc);
    }

    [Theory]
    [InlineData(0, "Queued", 2)]
    [InlineData(1, "Queued", 5)]
    [InlineData(2, "Failed", 0)]
    public void GetRequestDisposition_ShouldBoundProviderRateLimitRetries(int priorTransientFailures, string state, int seconds)
    {
        var result = policy.GetRequestDisposition(new(MarketCategoryInstrumentFailureCategory.RateLimited, true),
            priorTransientFailures, Now, Now.AddMinutes(1), Now.AddDays(1), false);
        Assert.Equal(state, result.State.ToString());
        Assert.Equal(Now.AddSeconds(seconds), result.EligibleAtUtc);
    }

    [Theory]
    [InlineData(false, "WaitingForWindow", "WindowClosed")]
    [InlineData(true, "Failed", "FullWindowExceeded")]
    public void GetRequestDisposition_ShouldOnlyFailAtCutoffIfTheAttemptHadTheFullWindow(
        bool hadFullWindow, string state, string reason)
    {
        var result = policy.GetRequestDisposition(new(MarketCategoryInstrumentFailureCategory.ScheduleClosed, false),
            1, Now, Now, Now.AddDays(1), hadFullWindow);
        Assert.Equal(state, result.State.ToString());
        Assert.Equal(reason, result.Reason);
        Assert.Equal(hadFullWindow ? Now : Now.AddDays(1), result.EligibleAtUtc);
    }
}
