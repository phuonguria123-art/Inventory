namespace Inventory.Application.Inventory.Dto.Issue;

public sealed record IssueLotSuggestionDto(
    IReadOnlyList<FefoLotDto> Allocations,
    int ShortageQuantity);
