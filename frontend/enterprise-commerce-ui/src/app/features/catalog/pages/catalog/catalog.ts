import { Component, OnInit, inject, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { Router } from '@angular/router';
import { ReactiveFormsModule, FormBuilder, Validators } from '@angular/forms';
import { AuthService } from '../../../../core/services/auth';
import { CatalogProduct, CatalogService } from '../../services/catalog';

@Component({
  imports: [CommonModule, ReactiveFormsModule],
  selector: 'app-catalog',
  styleUrl: './catalog.scss',
  templateUrl: './catalog.html',
})
export class Catalog implements OnInit {
  private readonly catalogApi = inject(CatalogService);
  private readonly auth = inject(AuthService);
  private readonly router = inject(Router);
  private readonly fb = inject(FormBuilder);
  readonly products = signal<CatalogProduct[]>([]);
  readonly loading = signal(true);
  readonly error = signal('');
  readonly managementOpen = signal(false);
  readonly editingId = signal<string | null>(null);
  readonly saving = signal(false);
  readonly total = signal(0);
  readonly pageNumber = signal(1);
  readonly pageSize = signal(12);
  readonly categories = signal<string[]>([]);
  readonly filterForm = this.fb.nonNullable.group({
    search: [''],
    category: [''],
    minPrice: [null as number | null],
    maxPrice: [null as number | null],
    sortBy: ['name' as 'name' | 'price'],
    sortOrder: ['asc' as 'asc' | 'desc']
  });
  readonly form = this.fb.nonNullable.group({
    name: ['', [Validators.required, Validators.maxLength(200)]],
    category: ['', [Validators.required, Validators.maxLength(100)]],
    price: [0, [Validators.required, Validators.min(0.01)]],
    stock: [0, [Validators.required, Validators.min(0), Validators.max(100000)]],
    isActive: [true]
  });

  canManage(): boolean {
    return this.auth.isSellerOrAdmin();
  }

  ngOnInit(): void {
    this.loadCatalog();
  }

  loadCatalog(): void {
    this.loading.set(true);
    this.error.set('');
    const filters = this.filterForm.getRawValue();
    this.catalogApi.getCatalog({
      pageNumber: this.pageNumber(),
      pageSize: this.pageSize(),
      search: filters.search || undefined,
      category: filters.category || undefined,
      isActive: true,
      minPrice: filters.minPrice ?? undefined,
      maxPrice: filters.maxPrice ?? undefined,
      sortBy: filters.sortBy,
      sortOrder: filters.sortOrder
    }).subscribe({
      next: response => {
        this.products.set(response.items);
        this.total.set(response.total);
        this.pageNumber.set(response.pageNumber);
        this.categories.set([...new Set(response.items.map(p => p.category))].sort());
        this.loading.set(false);
      },
      error: () => { this.error.set('Unable to load the product catalog.'); this.loading.set(false); }
    });
  }

  applyFilters(): void {
    this.pageNumber.set(1);
    this.loadCatalog();
  }

  resetFilters(): void {
    this.filterForm.reset({
      search: '',
      category: '',
      minPrice: null,
      maxPrice: null,
      sortBy: 'name',
      sortOrder: 'asc'
    });
    this.pageNumber.set(1);
    this.loadCatalog();
  }

  changePage(page: number): void {
    const maxPage = Math.max(1, Math.ceil(this.total() / this.pageSize()));
    this.pageNumber.set(Math.min(Math.max(1, page), maxPage));
    this.loadCatalog();
  }

  pageCount(): number {
    return Math.max(1, Math.ceil(this.total() / this.pageSize()));
  }

  openCreate(): void {
    this.editingId.set(null);
    this.form.reset({ name: '', category: '', price: 0, stock: 0, isActive: true });
    this.managementOpen.set(true);
  }

  openEdit(product: CatalogProduct): void {
    this.editingId.set(product.id);
    this.form.reset({
      name: product.name,
      category: product.category,
      price: product.price,
      stock: product.available,
      isActive: product.isActive
    });
    this.managementOpen.set(true);
  }

  closeManager(): void {
    this.managementOpen.set(false);
    this.editingId.set(null);
  }

  saveProduct(): void {
    if (this.form.invalid || this.saving()) {
      this.form.markAllAsTouched();
      return;
    }
    const value = this.form.getRawValue();
    const editingId = this.editingId();
    this.saving.set(true);
    this.error.set('');

    if (editingId) {
      this.catalogApi.updateProduct(editingId, value).subscribe({
        next: () => this.catalogApi.setAvailability(editingId, value.stock).subscribe({
          next: () => { this.saving.set(false); this.closeManager(); this.loadCatalog(); },
          error: () => { this.saving.set(false); this.error.set('Product updated, but inventory could not be updated.'); }
        }),
        error: () => { this.saving.set(false); this.error.set('Unable to update product.'); }
      });
      return;
    }

    this.catalogApi.createProduct(value).subscribe({
      next: product => this.catalogApi.setAvailability(product.id, value.stock).subscribe({
        next: () => { this.saving.set(false); this.closeManager(); this.loadCatalog(); },
        error: () => { this.saving.set(false); this.error.set('Product created, but inventory could not be initialized.'); }
      }),
      error: () => { this.saving.set(false); this.error.set('Unable to create product.'); }
    });
  }

  deleteProduct(product: CatalogProduct): void {
    if (!window.confirm(`Delete "${product.name}"?`)) return;
    this.catalogApi.deleteProduct(product.id).subscribe({
      next: () => this.catalogApi.deleteAvailability(product.id).subscribe({
        next: () => this.loadCatalog(),
        error: () => {
          this.loadCatalog();
          this.error.set('Product deleted, but stale inventory could not be removed.');
        }
      }),
      error: () => this.error.set('Unable to delete product.')
    });
  }

  buy(product: CatalogProduct): void {
    if (!this.auth.isAuthenticated()) {
      this.auth.openAuthPanel();
      return;
    }
    void this.router.navigate(['/orders/create'], { queryParams: { productId: product.id } });
  }
}
