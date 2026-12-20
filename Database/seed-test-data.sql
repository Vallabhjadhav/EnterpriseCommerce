/*
Run this after applying all EF Core migrations.
Identity users should be created by the development Identity seed endpoint:
POST https://localhost:7101/api/auth/seed-test-users
Header: X-Seed-Key: development-only-seed-key-change-in-production
*/

USE ProductDB;
MERGE dbo.Products AS target
USING (VALUES
    ('11111111-1111-1111-1111-111111111111', 'Laptop', 'Electronics', 65000.00, 20, 1, SYSDATETIME()),
    ('22222222-2222-2222-2222-222222222222', 'Headphones', 'Electronics', 2500.00, 50, 1, SYSDATETIME()),
    ('33333333-3333-3333-3333-333333333333', 'Keyboard', 'Electronics', 1800.00, 35, 1, SYSDATETIME())
) AS source (Id, Name, Category, Price, Stock, IsActive, UpdatedAt)
ON target.Id = source.Id
WHEN MATCHED THEN UPDATE SET
    Name = source.Name,
    Category = source.Category,
    Price = source.Price,
    Stock = source.Stock,
    IsActive = source.IsActive,
    UpdatedAt = source.UpdatedAt
WHEN NOT MATCHED THEN INSERT (Id, Name, Category, Price, Stock, IsActive, CreatedAt, UpdatedAt)
VALUES (source.Id, source.Name, source.Category, source.Price, source.Stock, source.IsActive, source.UpdatedAt, source.UpdatedAt);

USE InventoryDB;
MERGE dbo.InventoryItems AS target
USING (VALUES
    ('11111111-1111-1111-1111-111111111111', 20, 0, SYSDATETIME()),
    ('22222222-2222-2222-2222-222222222222', 50, 0, SYSDATETIME()),
    ('33333333-3333-3333-3333-333333333333', 35, 0, SYSDATETIME())
) AS source (ProductId, QuantityAvailable, QuantityReserved, UpdatedAt)
ON target.ProductId = source.ProductId
WHEN MATCHED THEN UPDATE SET
    QuantityAvailable = source.QuantityAvailable,
    QuantityReserved = source.QuantityReserved,
    UpdatedAt = source.UpdatedAt
WHEN NOT MATCHED THEN INSERT (ProductId, QuantityAvailable, QuantityReserved, UpdatedAt)
VALUES (source.ProductId, source.QuantityAvailable, source.QuantityReserved, source.UpdatedAt);

USE IdentityDB;
SELECT u.Id, u.Email, u.UserName, r.Name AS RoleName
FROM dbo.AspNetUsers u
LEFT JOIN dbo.AspNetUserRoles ur ON ur.UserId = u.Id
LEFT JOIN dbo.AspNetRoles r ON r.Id = ur.RoleId
WHERE u.Email IN (
    'admin@enterprisecommerce.local',
    'seller@enterprisecommerce.local',
    'customer@enterprisecommerce.local'
)
ORDER BY u.Email, r.Name;

USE InventoryDB;
SELECT ProductId, QuantityAvailable, QuantityReserved
FROM dbo.InventoryItems
ORDER BY ProductId;

USE ProductDB;
SELECT Id, Name, Category, Price, Stock, IsActive
FROM dbo.Products
ORDER BY Name;

USE OrderDB;
SELECT TOP (20) Id, OrderNumber, CustomerId, Status, TotalAmount, CreatedAt
FROM dbo.Orders
ORDER BY CreatedAt DESC;
