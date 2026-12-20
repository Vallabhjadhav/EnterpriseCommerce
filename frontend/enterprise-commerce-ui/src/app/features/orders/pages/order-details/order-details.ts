import { Component, OnInit, inject, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { OrderRecord, OrderService } from '../../services/order';
import { PaymentService } from '../../../payments/services/payment';

@Component({
  imports: [CommonModule, RouterLink],
  selector: 'app-order-details',
  styleUrl: './order-details.scss',
  templateUrl: './order-details.html',
})
export class OrderDetails implements OnInit {
  private readonly route = inject(ActivatedRoute);
  private readonly api = inject(OrderService);
  private readonly payments = inject(PaymentService);
  private readonly router = inject(Router);
  readonly order = signal<OrderRecord | null>(null);
  readonly error = signal('');

  ngOnInit(): void {
    const id = this.route.snapshot.paramMap.get('id');
    if (!id) { this.error.set('Invalid order ID'); return; }
    this.api.getOrderById(id).subscribe({
      next: order => this.order.set(order),
      error: () => this.error.set('Unable to load order')
    });
  }

  cancel(): void {
    const order = this.order();
    if (!order) return;
    this.api.cancelOrder(order.id).subscribe({
      next: updated => this.order.set(updated),
      error: err => this.error.set(err.error?.detail ?? 'Unable to cancel order')
    });
  }

  pay(): void {
    const order = this.order();
    if (!order) return;
    const idempotencyKey = `checkout-${order.id}-${crypto.randomUUID()}`;
    this.payments.createCheckout(order.id, idempotencyKey).subscribe({
      next: checkout => this.router.navigate(['/payments/mock', checkout.paymentId]),
      error: err => this.error.set(err.error?.detail ?? 'Unable to start payment')
    });
  }
}
