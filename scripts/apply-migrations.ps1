$ErrorActionPreference = "Stop"
Set-Location (Resolve-Path "$PSScriptRoot\..")

$common = "Server=localhost\SQLEXPRESS;Integrated Security=True;Encrypt=True;TrustServerCertificate=True;"
$env:ConnectionStrings__IdentityDb = "$common;Database=IdentityDB"
$env:ConnectionStrings__ProductDb = "$common;Database=ProductDB"
$env:ConnectionStrings__InventoryDb = "$common;Database=InventoryDB"
$env:ConnectionStrings__OrderDb = "$common;Database=OrderDB"
$env:ConnectionStrings__PaymentDb = "$common;Database=PaymentDB"
$env:ConnectionStrings__NotificationDb = "$common;Database=NotificationDB"

dotnet ef database update `
  --project Services/IdentityService/IdentityService.Infrastructure/IdentityService.Infrastructure.csproj `
  --startup-project Services/IdentityService/IdentityService.API/IdentityService.API.csproj `
  --context EnterpriseIdentityDbContext

dotnet ef database update `
  --project Services/ProductService/ProductService.Infrastructure/ProductService.Infrastructure.csproj `
  --startup-project Services/ProductService/ProductService.API/ProductService.API.csproj `
  --context ProductDbContext

dotnet ef database update `
  --project Services/InventoryService/InventoryService.Infrastructure/InventoryService.Infrastructure.csproj `
  --startup-project Services/InventoryService/InventoryService.API/InventoryService.API.csproj `
  --context InventoryDbContext

dotnet ef database update `
  --project Services/OrderService/OrderService.Infrastructure/OrderService.Infrastructure.csproj `
  --startup-project Services/OrderService/OrderService.API/OrderService.API.csproj `
  --context OrderDbContext

dotnet ef database update `
  --project Services/PaymentService/PaymentService.Infrastructure/PaymentService.Infrastructure.csproj `
  --startup-project Services/PaymentService/PaymentService.API/PaymentService.API.csproj `
  --context PaymentDbContext

dotnet ef database update `
  --project Services/NotificationService/NotificationService.Infrastructure/NotificationService.Infrastructure.csproj `
  --startup-project Services/NotificationService/NotificationService.API/NotificationService.API.csproj `
  --context NotificationDbContext
