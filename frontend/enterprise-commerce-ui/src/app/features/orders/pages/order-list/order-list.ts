import { Component, OnInit, inject, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { RouterLink } from '@angular/router';
import { OrderRecord, OrderService } from '../../services/order';

@Component({
  imports: [CommonModule, RouterLink],
  selector: 'app-order-list',
  styleUrl: './order-list.scss',
  templateUrl: './order-list.html',
})
export class OrderList implements OnInit {
  private readonly ordersApi = inject(OrderService);
  readonly orders = signal<OrderRecord[]>([]);
  readonly loading = signal(false);
  readonly error = signal('');

  ngOnInit(): void {
    this.loading.set(true);
    this.ordersApi.getMyOrders().subscribe({
      next: orders => { this.orders.set(orders); this.loading.set(false); },
      error: () => { this.error.set('Unable to load orders or authentication is missing.'); this.loading.set(false); }
    });
  }
}
