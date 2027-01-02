import { CurrencyPipe, DatePipe } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { Component, DestroyRef, inject, OnInit, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { RouterLink } from '@angular/router';
import { catchError, EMPTY, finalize, Subject, switchMap } from 'rxjs';
import { getApiErrorMessage } from '../../core/helpers/api-error.helper';
import { NotificationService } from '../../core/services/notification.service';
import { PermissionService } from '../../core/services/permission.service';
import { WarehouseModel } from '../../core/models/features-models/warehouse/warehouse.model';
import { WarehouseService } from '../warehouse/service/warehouse.service';
import { SalesOrderService, SalesOrderStatus, salesOrderStatuses, SalesOrderSummary } from './sales-order.service';

@Component({
  imports: [RouterLink, FormsModule, DatePipe, CurrencyPipe],
  templateUrl: './sales-order-list.html',
  styleUrl: './sales-order-list.scss',
})
export class SalesOrderList implements OnInit {
  private readonly orders = inject(SalesOrderService);
  private readonly warehouses = inject(WarehouseService);
  private readonly notification = inject(NotificationService);
  private readonly permissions = inject(PermissionService);
  private readonly destroyRef = inject(DestroyRef);
  private readonly pageRequests = new Subject<number>();

  readonly rows = signal<SalesOrderSummary[]>([]);
  readonly warehouseOptions = signal<WarehouseModel[]>([]);
  readonly page = signal(1);
  readonly totalPages = signal(0);
  readonly totalCount = signal(0);
  readonly loading = signal(false);
  readonly error = signal('');
  readonly statuses = salesOrderStatuses;
  readonly draft = SalesOrderStatus.Draft;
  statusFilter = '';
  warehouseFilter = '';
  private appliedStatus?: SalesOrderStatus;
  private appliedWarehouse = '';

  ngOnInit(): void {
    this.warehouses.getList().pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: warehouses => this.warehouseOptions.set(warehouses),
      error: err => this.notification.error(getApiErrorMessage(err, 'Không thể tải danh sách kho.')),
    });

    this.pageRequests.pipe(
      switchMap(page => {
        this.error.set('');
        this.loading.set(true);
        return this.orders.getPage(page, 15, this.appliedStatus, this.appliedWarehouse).pipe(
          catchError(err => {
            this.error.set(getApiErrorMessage(err, 'Không thể tải danh sách đơn bán.'));
            return EMPTY;
          }),
          finalize(() => this.loading.set(false)),
        );
      }),
      takeUntilDestroyed(this.destroyRef),
    ).subscribe(result => {
      this.rows.set(result.items);
      this.page.set(result.pageNumber);
      this.totalPages.set(result.totalPages);
      this.totalCount.set(result.totalCount);
    });
    this.loadPage(1);
  }

  loadPage(page: number): void {
    this.pageRequests.next(page);
  }

  applyFilters(): void {
    this.appliedStatus = this.statusFilter === '' ? undefined : Number(this.statusFilter);
    this.appliedWarehouse = this.warehouseFilter;
    this.loadPage(1);
  }

  clearFilters(): void {
    this.statusFilter = '';
    this.warehouseFilter = '';
    this.applyFilters();
  }

  statusLabel(status: SalesOrderStatus): string {
    return this.statuses.find(item => item.value === status)?.label ?? 'Không xác định';
  }

  hasPermission(permission: string): boolean {
    return this.permissions.getGrantedPolicy(permission);
  }
}
