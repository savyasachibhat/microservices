namespace MenuService.Models.Dtos;

public record MenuItemDto(
    int Id,
    string Name,
    string Category,
    string Description,
    decimal Price,
    int PrepMinutes,
    bool IsAvailable);

public record UpdateAvailabilityRequest(bool IsAvailable);
