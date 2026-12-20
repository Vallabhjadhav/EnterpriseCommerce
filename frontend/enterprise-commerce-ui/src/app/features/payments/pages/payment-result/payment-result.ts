import { Component, OnDestroy, OnInit, inject, signal } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { CommonModule } from '@angular/common';
import { Subscription, interval, switchMap, takeWhile } from 'rxjs';
import { PaymentService, PaymentView } from '../../services/payment';

@Component({
  imports: [CommonModule, RouterLink],
  selector: 'app-payment-result',
  styleUrl: './payment-result.scss',
  templateUrl: './payment-result.html',
})
export class PaymentResult implements OnInit, OnDestroy {
  private readonly route = inject(ActivatedRoute);
  private readonly payments = inject(PaymentService);
  readonly payment = signal<PaymentView | null>(null);
  readonly error = signal('');
  private subscription?: Subscription;

  ngOnInit(): void {
    const id = this.route.snapshot.queryParamMap.get('paymentId');
    if (!id) {
      this.error.set('Invalid payment ID');
      return;
    }
    this.subscription = interval(3000).pipe(
      switchMap(() => this.payments.getPayment(id)),
      takeWhile(view => !['Succeeded', 'Failed', 'Refunded'].includes(view.status), true)
    ).subscribe({
      next: view => this.payment.set(view),
      error: () => this.error.set('Unable to load payment status')
    });
  }

  ngOnDestroy(): void {
    this.subscription?.unsubscribe();
  }
}
