# SQL Express migration commands

SQL Server: `localhost\SQLEXPRESS`

Authentication: Windows Authentication

Databases:

- `IdentityDB`
- `ProductDB`
- `InventoryDB`
- `OrderDB`
- `PaymentDB`
- `NotificationDB`

Run these commands from `D:\E-Commerce`.

## Configure environment variables

```powershell
.\scripts\set-db-env.ps1
```

Or configure every variable manually:

```powershell
$common = "Server=localhost\SQLEXPRESS;Integrated Security=True;Encrypt=True;TrustServerCertificate=True;"
$env:ConnectionStrings__IdentityDb = "$common;Database=IdentityDB"
$env:ConnectionStrings__ProductDb = "$common;Database=ProductDB"
$env:ConnectionStrings__InventoryDb = "$common;Database=InventoryDB"
$env:ConnectionStrings__OrderDb = "$common;Database=OrderDB"
```

## Apply existing migrations

Identity:

```powershell
dotnet ef database update `
  --project Services/IdentityService/IdentityService.Infrastructure/IdentityService.Infrastructure.csproj `
  --startup-project Services/IdentityService/IdentityService.API/IdentityService.API.csproj `
  --context EnterpriseIdentityDbContext
```

Product:

```powershell
dotnet ef database update `
  --project Services/ProductService/ProductService.Infrastructure/ProductService.Infrastructure.csproj `
  --startup-project Services/ProductService/ProductService.API/ProductService.API.csproj `
  --context ProductDbContext
```

Inventory:

```powershell
dotnet ef database update `
  --project Services/InventoryService/InventoryService.Infrastructure/InventoryService.Infrastructure.csproj `
  --startup-project Services/InventoryService/InventoryService.API/InventoryService.API.csproj `
  --context InventoryDbContext
```

Order:

```powershell
dotnet ef database update `
  --project Services/OrderService/OrderService.Infrastructure/OrderService.Infrastructure.csproj `
  --startup-project Services/OrderService/OrderService.API/OrderService.API.csproj `
  --context OrderDbContext
```

Apply all four with the project script:

```powershell
.\scripts\apply-migrations.ps1
```

## Add a future migration

Identity:

```powershell
dotnet ef migrations add MigrationName `
  --project Services/IdentityService/IdentityService.Infrastructure/IdentityService.Infrastructure.csproj `
  --startup-project Services/IdentityService/IdentityService.API/IdentityService.API.csproj `
  --context EnterpriseIdentityDbContext `
  --output-dir Data/Migrations
```

Product:

```powershell
dotnet ef migrations add MigrationName `
  --project Services/ProductService/ProductService.Infrastructure/ProductService.Infrastructure.csproj `
  --startup-project Services/ProductService/ProductService.API/ProductService.API.csproj `
  --context ProductDbContext `
  --output-dir Data/Migrations
```

Inventory:

```powershell
dotnet ef migrations add MigrationName `
  --project Services/InventoryService/InventoryService.Infrastructure/InventoryService.Infrastructure.csproj `
  --startup-project Services/InventoryService/InventoryService.API/InventoryService.API.csproj `
  --context InventoryDbContext `
  --output-dir Data/Migrations
```

Order:

```powershell
dotnet ef migrations add MigrationName `
  --project Services/OrderService/OrderService.Infrastructure/OrderService.Infrastructure.csproj `
  --startup-project Services/OrderService/OrderService.API/OrderService.API.csproj `
  --context OrderDbContext `
  --output-dir Data/Migrations
```

## Test-data seed

```powershell
sqlcmd -S localhost\SQLEXPRESS -E -i Database\seed-test-data.sql
```

Identity users and roles:

```powershell
curl.exe -k -X POST `
  -H "X-Seed-Key: development-only-seed-key-change-in-production" `
  https://localhost:7101/api/auth/seed-test-users
```
