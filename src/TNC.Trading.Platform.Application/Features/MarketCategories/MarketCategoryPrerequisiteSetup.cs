namespace TNC.Trading.Platform.Application.Features.MarketCategories;

/// <summary>Configuration causes that defer a scheduled catalogue prerequisite.</summary>
internal enum MarketCategoryPrerequisiteSetup
{
    MissingCredentials,
    AllowanceUnavailable,
    AllowanceZero
}
