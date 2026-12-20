import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';

export interface CreateOrderRequest { items: { productId: string; quantity: number }[]; }
export interface OrderItem { productId: string; productName: string; unitPrice: number; quantity: number; totalPrice: number; }
export interface OrderRecord { id: string; customerId: string; orderNumber: string; status: string; totalAmount: number; createdAt: string; items: OrderItem[]; }
export interface OrderHistory { previousStatus: string | null; newStatus: string; reason: string; changedAt: string; }

@Injectable({ providedIn: 'root' })
export class OrderService {
  private readonly http = inject(HttpClient);
  private readonly url = '/api/orders';
  createOrder(request: CreateOrderRequest): Observable<OrderRecord> { return this.http.post<OrderRecord>(this.url, request); }
  getMyOrders(): Observable<OrderRecord[]> { return this.http.get<OrderRecord[]>(this.url); }
  getOrderById(id: string): Observable<OrderRecord> { return this.http.get<OrderRecord>(`${this.url}/${id}`); }
  cancelOrder(id: string): Observable<OrderRecord> { return this.http.post<OrderRecord>(`${this.url}/${id}/cancel`, {}); }
  getOrderHistory(id: string): Observable<OrderHistory[]> { return this.http.get<OrderHistory[]>(`${this.url}/${id}/history`); }
  getAllOrders(): Observable<OrderRecord[]> { return this.http.get<OrderRecord[]>(`${this.url}/admin`); }
}
