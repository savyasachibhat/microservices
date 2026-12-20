import { Component, OnDestroy, OnInit, inject } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { TiffinApiService } from './services/tiffin-api.service';
import { KitchenTicket, MenuItem, OrderItem } from './models/tiffin.models';

@Component({
  selector: 'app-root',
  standalone: true,
  imports: [CommonModule, FormsModule],
  templateUrl: './app.component.html',
  styleUrl: './app.component.css',
})
export class AppComponent implements OnInit, OnDestroy {
  private readonly api = inject(TiffinApiService);
  private pollTimer: ReturnType<typeof setInterval> | null = null;

  menu: MenuItem[] = [];
  orders: OrderItem[] = [];
  tickets: KitchenTicket[] = [];

  customerPresets = ['Aarav Sharma', 'Neha Patel', 'Rohan Iyer', 'Ananya Nair', 'Vikram Joshi'];
  customerName = 'Rohan Iyer';
  selectedMenuItemId: number | null = null;
  quantity = 1;
  deliveryNote = '';

  lastCorrelationId = '';
  highlightedCorrelationId = '';
  message = '';
  errorMessage = '';
  isSubmitting = false;

  ngOnInit(): void {
    this.refreshAll();
    this.pollTimer = setInterval(() => this.refreshOrdersAndKitchen(), 2000);
  }

  ngOnDestroy(): void {
    if (this.pollTimer) {
      clearInterval(this.pollTimer);
    }
  }

  refreshAll(): void {
    this.api.getMenu().subscribe({
      next: (items) => {
        this.menu = items;
        if (this.selectedMenuItemId === null && items.length > 0) {
          this.selectedMenuItemId = items[0].id;
        }
        this.errorMessage = '';
      },
      error: () => {
        this.errorMessage = 'Could not reach ApiGateway (http://localhost:5100). Start all 4 backend services first.';
      },
    });
    this.refreshOrdersAndKitchen();
  }

  refreshOrdersAndKitchen(): void {
    this.api.getOrders().subscribe({
      next: (orders) => (this.orders = orders),
      error: () => {},
    });
    this.api.getTickets().subscribe({
      next: (tickets) => (this.tickets = tickets),
      error: () => {},
    });
  }

  get selectedItem(): MenuItem | undefined {
    return this.menu.find((m) => m.id === Number(this.selectedMenuItemId));
  }

  selectMenuItem(item: MenuItem): void {
    this.selectedMenuItemId = item.id;
  }

  toggleAvailability(item: MenuItem, event: Event): void {
    event.stopPropagation();
    this.api.toggleAvailability(item.id, !item.isAvailable).subscribe({
      next: (updated) => {
        this.menu = this.menu.map((m) => (m.id === updated.id ? updated : m));
        this.message = `${updated.name} marked ${updated.isAvailable ? 'available' : 'sold out'}.`;
      },
      error: () => {
        this.errorMessage = 'Failed to update menu availability.';
      },
    });
  }

  placeOrder(): void {
    if (!this.selectedMenuItemId || !this.customerName.trim()) {
      return;
    }

    this.isSubmitting = true;
    this.message = '';
    this.errorMessage = '';

    this.api
      .placeOrder({
        customerName: this.customerName.trim(),
        menuItemId: Number(this.selectedMenuItemId),
        quantity: Number(this.quantity),
        deliveryNote: this.deliveryNote.trim() || null,
      })
      .subscribe({
        next: (response) => {
          this.isSubmitting = false;
          const corrId = response.headers.get('X-Correlation-Id') || response.body?.correlationId || '';
          this.lastCorrelationId = corrId;
          this.highlightedCorrelationId = corrId;
          this.deliveryNote = '';
          this.message = `Order #${response.body?.id} placed for ${response.body?.customerName} (₹${response.body?.totalAmount}).`;
          this.refreshOrdersAndKitchen();
        },
        error: (err) => {
          this.isSubmitting = false;
          this.errorMessage = err?.error?.message || 'Could not place order. Check that MenuService and RabbitMQ are running.';
        },
      });
  }

  advanceTicket(ticket: KitchenTicket): void {
    this.message = '';
    this.errorMessage = '';

    this.api.advanceTicket(ticket.orderId).subscribe({
      next: (response) => {
        const updated = response.body;
        if (updated) {
          this.highlightedCorrelationId = updated.correlationId;
          this.message = `Kitchen moved Order #${updated.orderId} to ${updated.status}. OrderService updates via RabbitMQ.`;
        }
        this.refreshOrdersAndKitchen();
      },
      error: (err) => {
        this.errorMessage = err?.error?.message || 'Failed to advance kitchen ticket.';
      },
    });
  }

  highlight(correlationId: string): void {
    this.highlightedCorrelationId = this.highlightedCorrelationId === correlationId ? '' : correlationId;
  }

  statusClass(status: string): string {
    return `badge badge-${status.toLowerCase()}`;
  }
}
