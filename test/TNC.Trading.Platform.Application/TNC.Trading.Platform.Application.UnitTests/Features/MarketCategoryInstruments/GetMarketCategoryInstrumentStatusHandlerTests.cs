using TNC.Trading.Platform.Application.Features.MarketCategories;

namespace TNC.Trading.Platform.Application.UnitTests.Features.MarketCategoryInstruments;

public sealed class GetMarketCategoryInstrumentStatusHandlerTests
{
    private static readonly DateTimeOffset NextDayOpening = new(2026, 9, 29, 9, 0, 0, TimeSpan.Zero);

    // WI2: one slot per day is due now while open and unobserved, not due at tomorrow's opening.
    [Theory]
    [InlineData(9)]
    [InlineData(10)]
    public async Task HandleAsync_ShouldReturnCurrentTime_WhenDailySlotIsDueAndUnobserved(int hour)
    {
        var harness = new MarketCategoryInstrumentCycleCoordinatorTests.CycleHarness();
        harness.AdvanceTo(new DateTimeOffset(2026, 9, 28, hour, 0, 0, TimeSpan.Zero));

        var result = await harness.ReadStatusAsync();

        Assert.True(result.IsDue);
        Assert.Equal(0, result.CurrentSlot);
        Assert.Equal(harness.Now, result.NextWakeUpUtc);
        Assert.Null(result.PauseReason);
    }

    // WI2: a terminal outcome remains visible and the next check is tomorrow rather than now.
    [Theory]
    [InlineData("Completed", null)]
    [InlineData("Failed", "BudgetExhausted")]
    public async Task HandleAsync_ShouldKeepSavedOutcomeAndNextBoundary_WhenDailySlotWasObserved(
        string outcome, string? safeError)
    {
        var harness = new MarketCategoryInstrumentCycleCoordinatorTests.CycleHarness();
        if (safeError is not null)
        {
            harness.ConfigureCatalogueFailure(MarketCategoriesFailureCategory.AllowanceExceeded);
        }

        await harness.ExecuteAsync(CancellationToken.None);
        var result = await harness.ReadStatusAsync(outcome, 0, safeError);

        Assert.False(result.IsDue);
        Assert.Equal(NextDayOpening, result.NextWakeUpUtc);
        Assert.Equal("SlotAlreadyObserved", result.PauseReason);
        Assert.Equal(outcome, result.CollectionStatus?.CycleOutcome);
        Assert.Equal(safeError, result.CollectionStatus?.SafeCategoryFailure);
    }

    // WI2: in-flight work and setup waiting must not be relabelled as newly due work.
    [Theory]
    [InlineData("Running", null)]
    [InlineData("Pending", null)]
    [InlineData("Pending", "AllowanceZero")]
    public async Task HandleAsync_ShouldKeepSavedState_WhenCurrentSlotIsInProgress(string outcome, string? safeError)
    {
        var harness = new MarketCategoryInstrumentCycleCoordinatorTests.CycleHarness();

        var result = await harness.ReadStatusAsync(outcome, 0, safeError);

        Assert.False(result.IsDue);
        Assert.Equal(0, result.CurrentSlot);
        Assert.Equal(NextDayOpening, result.NextWakeUpUtc);
        Assert.Equal(outcome, result.CollectionStatus?.CycleOutcome);
        Assert.Equal(safeError, result.CollectionStatus?.SafeCategoryFailure);
    }

    // WI2: a prior slot's state must not hide a new slot at its actual same-day boundary.
    [Fact]
    public async Task HandleAsync_ShouldReportSecondSlotAtItsBoundary_WhenEarlierSlotRemainsPending()
    {
        var harness = new MarketCategoryInstrumentCycleCoordinatorTests.CycleHarness();
        harness.ConfigureFrequency(2);
        var boundary = new DateTimeOffset(2026, 9, 28, 13, 0, 0, TimeSpan.Zero);

        var before = await harness.ReadStatusAsync("Pending", 0);
        Assert.False(before.IsDue);
        Assert.Equal(boundary, before.NextWakeUpUtc);

        harness.AdvanceTo(boundary);
        var atBoundary = await harness.ReadStatusAsync("Pending", 0);
        Assert.True(atBoundary.IsDue);
        Assert.Equal(1, atBoundary.CurrentSlot);
        Assert.Equal(boundary, atBoundary.NextWakeUpUtc);
        Assert.Equal("Pending", atBoundary.CollectionStatus?.CycleOutcome);
    }

    // WI2: before opening and at exclusive closure, inactive time reports the next opening.
    [Theory]
    [InlineData(8, 28)]
    [InlineData(17, 29)]
    public async Task HandleAsync_ShouldReturnNextOpening_WhenOutsideTradingWindow(int hour, int expectedDay)
    {
        var harness = new MarketCategoryInstrumentCycleCoordinatorTests.CycleHarness();
        harness.AdvanceTo(new DateTimeOffset(2026, 9, 28, hour, 0, 0, TimeSpan.Zero));

        var result = await harness.ReadStatusAsync();

        Assert.False(result.IsDue);
        Assert.Equal("ScheduleInactive", result.PauseReason);
        Assert.Equal(new DateTimeOffset(2026, 9, expectedDay, 9, 0, 0, TimeSpan.Zero), result.NextWakeUpUtc);
    }
}
