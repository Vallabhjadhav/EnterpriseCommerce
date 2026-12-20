import { Component, OnInit, inject, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { OrderRecord, OrderService } from '../../services/order';

@Component({
  imports: [CommonModule],
  selector: 'app-admin-orders',
  styleUrl: './admin-orders.scss',
  templateUrl: './admin-orders.html',
})
export class AdminOrders implements OnInit {
  private readonly api = inject(OrderService);
  readonly orders = signal<OrderRecord[]>([]);
  readonly error = signal('');
  ngOnInit(): void {
    this.api.getAllOrders().subscribe({
      next: orders => this.orders.set(orders),
      error: () => this.error.set('Admin access required')
    });
  }
}
