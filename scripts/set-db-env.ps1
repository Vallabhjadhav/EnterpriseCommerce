$common = "Server=localhost\SQLEXPRESS;Integrated Security=True;Encrypt=True;TrustServerCertificate=True;"
$env:ConnectionStrings__IdentityDb = "$common;Database=IdentityDB"
$env:ConnectionStrings__ProductDb = "$common;Database=ProductDB"
$env:ConnectionStrings__InventoryDb = "$common;Database=InventoryDB"
$env:ConnectionStrings__OrderDb = "$common;Database=OrderDB"
$env:ConnectionStrings__PaymentDb = "$common;Database=PaymentDB"
$env:ConnectionStrings__NotificationDb = "$common;Database=NotificationDB"

Write-Host "Windows-authentication database environment variables configured for this PowerShell process."
