import { Component, inject, signal } from '@angular/core';
import { ReactiveFormsModule, FormBuilder, Validators } from '@angular/forms';
import { ActivatedRoute, Router } from '@angular/router';
import { OrderService } from '../../services/order';

@Component({
  imports: [ReactiveFormsModule],
  selector: 'app-create-order',
  styleUrl: './create-order.scss',
  templateUrl: './create-order.html',
})
export class CreateOrder {
  private readonly fb = inject(FormBuilder);
  private readonly api = inject(OrderService);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  readonly saving = signal(false);
  readonly error = signal('');
  readonly form = this.fb.nonNullable.group({
    productId: ['11111111-1111-1111-1111-111111111111', Validators.required],
    quantity: [1, [Validators.required, Validators.min(1), Validators.max(100)]]
  });

  constructor() {
    const productId = this.route.snapshot.queryParamMap.get('productId');
    if (productId) this.form.patchValue({ productId });
  }

  submit(): void {
    if (this.form.invalid) { this.form.markAllAsTouched(); return; }
    const value = this.form.getRawValue();
    this.saving.set(true);
    this.api.createOrder({ items: [{ productId: value.productId, quantity: value.quantity }] }).subscribe({
      next: order => { this.saving.set(false); void this.router.navigate(['/orders', order.id]); },
      error: err => { this.saving.set(false); this.error.set(err.error?.detail ?? 'Unable to place order.'); }
    });
  }
}
