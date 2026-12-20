import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable, forkJoin, map } from 'rxjs';

export interface Product {
  id: string;
  name: string;
  category: string;
  price: number;
  stock: number;
  isActive: boolean;
}

export interface InventoryAvailability {
  productId: string;
  available: number;
  reserved: number;
}

export interface CatalogProduct extends Product {
  available: number;
  reserved: number;
}

export interface CatalogFilters {
  pageNumber: number;
  pageSize: number;
  search?: string;
  category?: string;
  isActive?: boolean;
  minPrice?: number;
  maxPrice?: number;
  sortBy?: 'name' | 'price';
  sortOrder?: 'asc' | 'desc';
}

export interface CatalogResponse {
  items: CatalogProduct[];
  total: number;
  pageNumber: number;
  pageSize: number;
}

@Injectable({ providedIn: 'root' })
export class CatalogService {
  private readonly http = inject(HttpClient);

  getCatalog(filters: CatalogFilters): Observable<CatalogResponse> {
    let params = new HttpParams()
      .set('pageNumber', filters.pageNumber)
      .set('pageSize', filters.pageSize);
    if (filters.search) params = params.set('search', filters.search);
    if (filters.category) params = params.set('category', filters.category);
    if (filters.isActive !== undefined) params = params.set('isActive', filters.isActive);
    if (filters.minPrice !== undefined) params = params.set('minPrice', filters.minPrice);
    if (filters.maxPrice !== undefined) params = params.set('maxPrice', filters.maxPrice);
    if (filters.sortBy) params = params.set('sortBy', filters.sortBy);
    if (filters.sortOrder) params = params.set('sortOrder', filters.sortOrder);

    return forkJoin({
      products: this.http.get<{ items: Product[]; total: number; pageNumber: number; pageSize: number }>('/api/products', { params }),
      inventory: this.http.get<InventoryAvailability[]>('/api/inventory/availability')
    }).pipe(
      map(({ products, inventory }) => {
        const items = products.items.map(product => {
        const stock = inventory.find(item => item.productId === product.id);
        return {
          ...product,
          available: stock?.available ?? product.stock,
          reserved: stock?.reserved ?? 0
        };
        });
        return {
          items,
          total: products.total,
          pageNumber: products.pageNumber,
          pageSize: products.pageSize
        };
      })
    );
  }

  createProduct(product: Omit<Product, 'id'>): Observable<Product> {
    return this.http.post<Product>('/api/products', { id: '00000000-0000-0000-0000-000000000000', ...product });
  }

  updateProduct(id: string, product: Omit<Product, 'id'>): Observable<Product> {
    return this.http.put<Product>(`/api/products/${id}`, { id, ...product });
  }

  deleteProduct(id: string): Observable<void> {
    return this.http.delete<void>(`/api/products/${id}`);
  }

  setAvailability(productId: string, available: number): Observable<InventoryAvailability> {
    return this.http.put<InventoryAvailability>(`/api/inventory/availability/${productId}`, { available });
  }

  deleteAvailability(productId: string): Observable<void> {
    return this.http.delete<void>(`/api/inventory/availability/${productId}`);
  }
}
