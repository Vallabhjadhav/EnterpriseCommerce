import { Component, OnInit, inject, signal } from '@angular/core';
import { ActivatedRoute, Router } from '@angular/router';
import { PaymentService } from '../../services/payment';

@Component({
  imports: [],
  selector: 'app-razorpay-checkout',
  styleUrl: './razorpay-checkout.scss',
  templateUrl: './razorpay-checkout.html',
})
export class RazorpayCheckout implements OnInit {
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly payments = inject(PaymentService);
  readonly error = signal('');

  ngOnInit(): void {
    const paymentId = this.route.snapshot.paramMap.get('id');
    if (!paymentId) {
      this.error.set('Invalid payment ID');
      return;
    }
    this.payments.getConfig().subscribe({
      next: config => {
        if (config.provider !== 'Razorpay' || !config.keyId) {
          this.error.set('Razorpay sandbox credentials are not configured');
          return;
        }
        this.payments.getPayment(paymentId).subscribe({
          next: payment => this.openCheckout(config.keyId, payment),
          error: () => this.error.set('Unable to load Razorpay checkout')
        });
      },
      error: () => this.error.set('Unable to load payment configuration')
    });
  }

  private openCheckout(keyId: string, payment: { id: string; orderId: string; amount: number; currency: string; providerCheckoutId: string | null }): void {
    if (!payment.providerCheckoutId) {
      this.error.set('Razorpay order ID is missing');
      return;
    }
    const script = document.createElement('script');
    script.src = 'https://checkout.razorpay.com/v1/checkout.js';
    script.onload = () => {
      const razorpayWindow = window as unknown as {
        Razorpay: new (options: Record<string, unknown>) => { open(): void };
      };
      const checkout = new razorpayWindow.Razorpay({
        key: keyId,
        amount: Math.round(payment.amount * 100),
        currency: payment.currency,
        name: 'EnterpriseCommerce',
        description: `Order ${payment.orderId}`,
        order_id: payment.providerCheckoutId,
        handler: () => this.router.navigate(['/payments/result'], { queryParams: { paymentId: payment.id } })
      });
      checkout.open();
    };
    script.onerror = () => this.error.set('Unable to load Razorpay Checkout');
    document.body.appendChild(script);
  }
}
