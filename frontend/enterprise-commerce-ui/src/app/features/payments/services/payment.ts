import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';

export interface CheckoutResponse {
  paymentId: string;
  providerCheckoutId: string;
  checkoutUrl: string;
  status: string;
}

export interface PaymentView {
  id: string;
  orderId: string;
  status: 'Pending' | 'ProviderPending' | 'Succeeded' | 'Failed' | 'RefundPending' | 'Refunded';
  amount: number;
  currency: string;
  providerCheckoutId: string | null;
}

@Injectable({ providedIn: 'root' })
export class PaymentService {
  private readonly http = inject(HttpClient);

  createCheckout(orderId: string, idempotencyKey: string): Observable<CheckoutResponse> {
    return this.http.post<CheckoutResponse>('/api/payments/checkout',
      { orderId, idempotencyKey });
  }

  getPayment(id: string): Observable<PaymentView> {
    return this.http.get<PaymentView>(`/api/payments/${id}`);
  }

  sendMockSuccess(paymentId: string): Observable<unknown> {
    return this.http.post('/api/payments/webhooks/mock', {
      eventId: `mock-success-${paymentId}`,
      paymentId,
      success: true,
      providerPaymentId: `mock_payment_${paymentId}`
    }, { headers: { 'X-Mock-Signature': 'dev-only-test-signature' } });
  }
}
