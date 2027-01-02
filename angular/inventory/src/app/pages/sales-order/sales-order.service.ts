import { HttpClient, HttpParams } from '@angular/common/http';
import { inject, Injectable } from '@angular/core';
import { EMPTY, expand, reduce } from 'rxjs';
import { PagedResult } from '../../core/models/common/paged-result.model';
import { environment } from '../../../environments/environment';

export enum SalesOrderStatus {
  Draft = 0,
  Confirmed = 1,
  Completed = 2,
  Cancelled = 3,
}

export const salesOrderStatuses = [
  { value: SalesOrderStatus.Draft, label: 'Nháp' },
  { value: SalesOrderStatus.Confirmed, label: 'Đã xác nhận' },
  { value: SalesOrderStatus.Completed, label: 'Hoàn tất' },
  { value: SalesOrderStatus.Cancelled, label: 'Đã hủy' },
];

export interface SalesOrderSummary {
  id: string;
  code: string;
  customerName: string;
  warehouseId: string;
  warehouseName: string;
  createdAt: string;
  shippingFee: number;
  totalPrice: number;
  status: SalesOrderStatus;
}

export interface SalesOrderLineInput {
  productId: string;
  quantity: number;
  unitPrice: number;
  note?: string | null;
}

export interface SalesOrderDetail extends SalesOrderSummary {
  createdByUserId: string;
  lines: (SalesOrderLineInput & { id: string; productName: string })[];
}

export interface SaveSalesOrderRequest {
  customerName: string;
  warehouseId: string;
  shippingFee: number;
  lines: SalesOrderLineInput[];
}

interface IssueSuggestion {
  allocations: { batchNumber: string; quantity: number }[];
  shortageQuantity: number;
}

interface CompleteSalesOrderRequest {
  notes?: string;
  lines: { salesOrderDetailId: string; lots: { batchNumber: string; quantity: number }[] }[];
}

@Injectable({ providedIn: 'root' })
export class SalesOrderService {
  private readonly http = inject(HttpClient);
  private readonly url = environment.apis.default.url + '/api/sales-orders';

  getPage(pageNumber: number, pageSize: number, status?: SalesOrderStatus, warehouseId?: string) {
    let params = new HttpParams().set('pageNumber', pageNumber).set('pageSize', pageSize);
    if (status !== undefined) params = params.set('status', status);
    if (warehouseId) params = params.set('warehouseId', warehouseId);
    return this.http.get<PagedResult<SalesOrderSummary>>(this.url, { params });
  }

  getConfirmedOrders(warehouseId: string) {
    const getPage = (page: number) => this.getPage(page, 100, SalesOrderStatus.Confirmed, warehouseId);
    return getPage(1).pipe(
      expand(page => page.pageNumber < page.totalPages ? getPage(page.pageNumber + 1) : EMPTY),
      reduce((orders, page) => [...orders, ...page.items], [] as SalesOrderSummary[]),
    );
  }

  getOrder(id: string) {
    return this.http.get<SalesOrderDetail>(`${this.url}/${id}`);
  }

  create(request: SaveSalesOrderRequest) {
    return this.http.post<SalesOrderDetail>(this.url, request);
  }

  update(id: string, request: SaveSalesOrderRequest) {
    return this.http.put<void>(`${this.url}/${id}`, request);
  }

  confirm(id: string) {
    return this.http.put<void>(`${this.url}/${id}/confirm`, null);
  }

  cancel(id: string) {
    return this.http.put<void>(`${this.url}/${id}/cancel`, null);
  }

  suggestLots(id: string, detailId: string) {
    return this.http.get<IssueSuggestion>(`${this.url}/${id}/lines/${detailId}/issue-suggestion`);
  }

  complete(id: string, request: CompleteSalesOrderRequest) {
    return this.http.post<void>(`${this.url}/${id}/complete`, request);
  }
}
