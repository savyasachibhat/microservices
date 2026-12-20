import { Injectable, inject } from '@angular/core';
import { HttpClient, HttpResponse } from '@angular/common/http';
import { Observable } from 'rxjs';
import { environment } from '../../environments/environment';
import { CreateOrderRequest, KitchenTicket, MenuItem, OrderItem } from '../models/tiffin.models';

@Injectable({ providedIn: 'root' })
export class TiffinApiService {
  private readonly http = inject(HttpClient);
  private readonly baseUrl = environment.apiGatewayUrl;

  getMenu(): Observable<MenuItem[]> {
    return this.http.get<MenuItem[]>(`${this.baseUrl}/api/menu`);
  }

  toggleAvailability(id: number, isAvailable: boolean): Observable<MenuItem> {
    return this.http.patch<MenuItem>(`${this.baseUrl}/api/menu/${id}/availability`, { isAvailable });
  }

  getOrders(): Observable<OrderItem[]> {
    return this.http.get<OrderItem[]>(`${this.baseUrl}/api/orders`);
  }

  placeOrder(request: CreateOrderRequest): Observable<HttpResponse<OrderItem>> {
    return this.http.post<OrderItem>(`${this.baseUrl}/api/orders`, request, { observe: 'response' });
  }

  getTickets(): Observable<KitchenTicket[]> {
    return this.http.get<KitchenTicket[]>(`${this.baseUrl}/api/kitchen/tickets`);
  }

  advanceTicket(orderId: number): Observable<HttpResponse<KitchenTicket>> {
    return this.http.post<KitchenTicket>(
      `${this.baseUrl}/api/kitchen/tickets/${orderId}/advance`,
      {},
      { observe: 'response' }
    );
  }
}
