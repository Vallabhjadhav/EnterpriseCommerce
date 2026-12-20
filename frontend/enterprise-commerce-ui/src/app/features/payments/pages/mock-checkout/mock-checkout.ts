import { Component, OnInit, inject, signal } from '@angular/core';
import { ActivatedRoute, Router } from '@angular/router';
import { PaymentService } from '../../services/payment';

@Component({
  imports: [],
  selector: 'app-mock-checkout',
  styleUrl: './mock-checkout.scss',
  templateUrl: './mock-checkout.html',
})
export class MockCheckout implements OnInit {
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly payments = inject(PaymentService);
  readonly error = signal('');

  ngOnInit(): void {
    const paymentId = this.route.snapshot.paramMap.get('id');
    if (!paymentId) {
      this.error.set('Invalid mock payment ID');
      return;
    }
    this.payments.sendMockSuccess(paymentId).subscribe({
      next: () => this.router.navigate(['/payments/result'], { queryParams: { paymentId } }),
      error: () => this.error.set('Mock webhook failed')
    });
  }
}
