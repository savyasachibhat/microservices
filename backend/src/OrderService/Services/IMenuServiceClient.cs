using OrderService.Models.Dtos;

namespace OrderService.Services;

public interface IMenuServiceClient
{
    Task<MenuItemSnapshot?> GetMenuItemAsync(int menuItemId, CancellationToken cancellationToken = default);
}
