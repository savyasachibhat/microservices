export interface MenuItem {
  id: number;
  name: string;
  category: string;
  description: string;
  price: number;
  prepMinutes: number;
  isAvailable: boolean;
}

export interface OrderItem {
  id: number;
  customerName: string;
  menuItemId: number;
  itemName: string;
  unitPrice: number;
  quantity: number;
  totalAmount: number;
  deliveryNote: string | null;
  status: string;
  correlationId: string;
  traceId: string;
  placedAtUtc: string;
  updatedAtUtc: string;
}

export interface CreateOrderRequest {
  customerName: string;
  menuItemId: number;
  quantity: number;
  deliveryNote: string | null;
}

export interface KitchenTicket {
  id: number;
  orderId: number;
  customerName: string;
  itemName: string;
  quantity: number;
  deliveryNote: string | null;
  status: string;
  correlationId: string;
  receivedAtUtc: string;
  updatedAtUtc: string;
  canAdvance: boolean;
}
