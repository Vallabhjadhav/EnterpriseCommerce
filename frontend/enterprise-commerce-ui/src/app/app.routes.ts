import { Routes } from '@angular/router';

export const routes: Routes = [
  { path: '', redirectTo: 'products', pathMatch: 'full' },
  { path: 'products', loadComponent: () => import('./features/catalog/pages/catalog/catalog').then(m => m.Catalog) },
  { path: 'orders', loadComponent: () => import('./features/orders/pages/order-list/order-list').then(m => m.OrderList) },
  { path: 'orders/create', loadComponent: () => import('./features/orders/pages/create-order/create-order').then(m => m.CreateOrder) },
  { path: 'orders/admin', loadComponent: () => import('./features/orders/pages/admin-orders/admin-orders').then(m => m.AdminOrders) },
  { path: 'orders/:id', loadComponent: () => import('./features/orders/pages/order-details/order-details').then(m => m.OrderDetails) }
];
