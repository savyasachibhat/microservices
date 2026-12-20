using MenuService.Models.Entities;

namespace MenuService.Data;

public static class MenuDbSeeder
{
    public static void Seed(MenuDbContext db)
    {
        if (db.MenuItems.Any())
        {
            return;
        }

        db.MenuItems.AddRange(
            new MenuItem
            {
                Id = 1,
                Name = "Paneer Butter Masala Meal",
                Category = "North Indian",
                Description = "Creamy paneer curry with 3 phulkas, jeera rice, and raita",
                Price = 220m,
                PrepMinutes = 15,
                IsAvailable = true
            },
            new MenuItem
            {
                Id = 2,
                Name = "Masala Dosa Combo",
                Category = "South Indian",
                Description = "Crisp masala dosa with hot sambar and coconut chutney",
                Price = 150m,
                PrepMinutes = 10,
                IsAvailable = true
            },
            new MenuItem
            {
                Id = 3,
                Name = "Dal Tadka Thali",
                Category = "Homestyle",
                Description = "Yellow dal tadka, seasonal sabzi, 3 chapatis, rice, and salad",
                Price = 170m,
                PrepMinutes = 12,
                IsAvailable = true
            },
            new MenuItem
            {
                Id = 4,
                Name = "Rajma Chawal Bowl",
                Category = "North Indian",
                Description = "Slow-cooked Punjabi rajma over steamed basmati rice with pickle",
                Price = 160m,
                PrepMinutes = 10,
                IsAvailable = true
            },
            new MenuItem
            {
                Id = 5,
                Name = "Hyderabadi Veg Biryani Box",
                Category = "Rice Special",
                Description = "Fragrant dum biryani with mirchi ka salan and onion raita",
                Price = 210m,
                PrepMinutes = 18,
                IsAvailable = true
            },
            new MenuItem
            {
                Id = 6,
                Name = "Aloo Paratha Plate",
                Category = "Tiffin",
                Description = "Two stuffed wheat parathas with curd, butter, and mango pickle",
                Price = 130m,
                PrepMinutes = 12,
                IsAvailable = true
            });

        db.SaveChanges();
    }
}
