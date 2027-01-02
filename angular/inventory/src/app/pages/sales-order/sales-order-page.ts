import { CurrencyPipe, DatePipe } from '@angular/common';
import { Component, DestroyRef, inject, OnInit, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { catchError, EMPTY, expand, finalize, forkJoin, Observable, reduce, switchMap } from 'rxjs';
import { getApiErrorMessage } from '../../core/helpers/api-error.helper';
import { ProductModel } from '../../core/models/features-models/product/product.model';
import { WarehouseModel } from '../../core/models/features-models/warehouse/warehouse.model';
import { NotificationService } from '../../core/services/notification.service';
import { PermissionService } from '../../core/services/permission.service';
import { ProductService } from '../product/service/product.service';
import { WarehouseService } from '../warehouse/service/warehouse.service';
import {
  SalesOrderDetail, SalesOrderLineInput, SalesOrderService, SalesOrderStatus, salesOrderStatuses, SaveSalesOrderRequest,
} from './sales-order.service';

@Component({
  imports: [RouterLink, ReactiveFormsModule, CurrencyPipe, DatePipe],
  templateUrl: './sales-order-page.html',
  styleUrl: './sales-orders.scss',
})
export class SalesOrderPage implements OnInit {
  private readonly orders = inject(SalesOrderService);
  private readonly products = inject(ProductService);
  private readonly warehouses = inject(WarehouseService);
  private readonly permissions = inject(PermissionService);
  private readonly notification = inject(NotificationService);
  private readonly fb = inject(FormBuilder).nonNullable;
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly destroyRef = inject(DestroyRef);

  readonly mode = this.route.snapshot.data['mode'] as 'create' | 'edit' | 'detail';
  readonly status = SalesOrderStatus;
  readonly order = signal<SalesOrderDetail | null>(null);
  readonly productOptions = signal<ProductModel[]>([]);
  readonly warehouseOptions = signal<WarehouseModel[]>([]);
  readonly loading = signal(false);
  readonly busy = signal(false);
  readonly error = signal('');
  readonly pendingAction = signal<'confirm' | 'cancel' | null>(null);
  readonly form = this.fb.group({
    customerName: ['', Validators.required],
    warehouseId: ['', Validators.required],
    shippingFee: [0, [Validators.required, Validators.min(0)]],
    lines: this.fb.array([this.createLine()]),
  });

  get lines() { return this.form.controls.lines; }

  ngOnInit(): void {
    if (this.mode === 'create') {
      this.loadOptions();
      return;
    }
    this.route.paramMap.pipe(
      switchMap(params => {
        this.order.set(null);
        this.error.set('');
        this.pendingAction.set(null);
        this.loading.set(true);
        return this.orders.getOrder(params.get('id')!).pipe(
          catchError(err => {
            this.error.set(getApiErrorMessage(err, 'Không thể tải đơn bán.'));
            return EMPTY;
          }),
          finalize(() => this.loading.set(false)),
        );
      }),
      takeUntilDestroyed(this.destroyRef),
    ).subscribe(order => {
      this.order.set(order);
      if (this.mode === 'edit') {
        if (order.status !== SalesOrderStatus.Draft) {
          this.router.navigate(['/sales-orders', order.id], { replaceUrl: true });
          return;
        }
        this.form.patchValue({ customerName: order.customerName, warehouseId: order.warehouseId, shippingFee: order.shippingFee });
        this.lines.clear();
        for (const line of order.lines) this.lines.push(this.createLine(line));
        this.loadOptions();
      }
    });
  }

  private createLine(line?: SalesOrderLineInput) {
    return this.fb.group({
      productId: [line?.productId ?? '', Validators.required],
      quantity: [line?.quantity ?? 1, [Validators.required, Validators.min(1), Validators.max(2_147_483_647), Validators.pattern(/^\d+$/)]],
      unitPrice: [line?.unitPrice ?? 0, [Validators.required, Validators.min(0)]],
      note: [line?.note ?? ''],
    });
  }

  private loadOptions(): void {
    const getPage = (page: number) => this.products.getProducts(page, 100);
    this.loading.set(true);
    forkJoin({
      warehouses: this.warehouses.getList(),
      products: getPage(1).pipe(
        expand(page => page.pageNumber < page.totalPages ? getPage(page.pageNumber + 1) : EMPTY),
        reduce((options, page) => [...options, ...page.items], [] as ProductModel[]),
      ),
    }).pipe(
      takeUntilDestroyed(this.destroyRef),
      finalize(() => this.loading.set(false)),
    ).subscribe({
      next: options => {
        this.productOptions.set(options.products);
        this.warehouseOptions.set(options.warehouses);
      },
      error: err => this.error.set(getApiErrorMessage(err, 'Không thể tải sản phẩm và kho xuất.')),
    });
  }

  addLine(): void {
    this.lines.push(this.createLine());
  }

  removeLine(index: number): void {
    if (this.lines.length > 1) this.lines.removeAt(index);
  }

  isDuplicateProduct(index: number): boolean {
    const productId = this.lines.at(index).controls.productId.value;
    return !!productId && this.lines.controls.some((line, i) => i !== index && line.controls.productId.value === productId);
  }

  estimatedTotal(): number {
    const value = this.form.getRawValue();
    return (value.shippingFee ?? 0) + value.lines.reduce((sum, line) => sum + line.quantity * line.unitPrice, 0);
  }

  save(): void {
    if (this.busy() || this.loading() ||
        !this.hasPermission(this.mode === 'create' ? 'sales-order.create' : 'sales-order.update')) return;
    this.form.markAllAsTouched();
    const value = this.form.getRawValue();
    if (this.form.invalid || !value.customerName.trim() || !value.lines.length ||
        this.lines.controls.some((_, index) => this.isDuplicateProduct(index))) {
      this.notification.warning('Vui lòng kiểm tra tên khách, kho xuất và các dòng sản phẩm.');
      return;
    }

    const request: SaveSalesOrderRequest = {
      customerName: value.customerName.trim(),
      warehouseId: value.warehouseId,
      shippingFee: value.shippingFee,
      lines: value.lines.map(line => ({ ...line, note: line.note.trim() || null })),
    };
    if (this.mode === 'create') {
      this.run(this.orders.create(request), order => this.router.navigate(['/sales-orders', order.id]));
    } else {
      const order = this.order();
      if (order?.status === SalesOrderStatus.Draft)
        this.run(this.orders.update(order.id, request), () => this.router.navigate(['/sales-orders', order.id]));
    }
  }

  statusLabel(status: SalesOrderStatus): string {
    return salesOrderStatuses.find(item => item.value === status)?.label ?? 'Không xác định';
  }

  canIssue(): boolean {
    return this.hasPermission('sales-order.complete && inventory.issue');
  }

  hasPermission(permission: string): boolean {
    return this.permissions.getGrantedPolicy(permission);
  }

  applyAction(): void {
    const order = this.order();
    const action = this.pendingAction();
    if (!order || !action || this.busy()) return;
    if (!this.hasPermission(action === 'confirm' ? 'sales-order.confirm' : 'sales-order.cancel')) return;
    if (action === 'confirm' && order.status !== SalesOrderStatus.Draft) return;
    if (action === 'cancel' && order.status !== SalesOrderStatus.Draft && order.status !== SalesOrderStatus.Confirmed) return;

    const operation = action === 'confirm' ? this.orders.confirm(order.id) : this.orders.cancel(order.id);
    this.run(operation.pipe(switchMap(() => this.orders.getOrder(order.id))), updated => {
      this.order.set(updated);
      this.pendingAction.set(null);
    });
  }

  private run<T>(operation: Observable<T>, onSuccess: (result: T) => void): void {
    this.busy.set(true);
    operation.pipe(
      takeUntilDestroyed(this.destroyRef),
      finalize(() => this.busy.set(false)),
    ).subscribe({
      next: result => {
        this.notification.success('Đã cập nhật đơn bán.');
        onSuccess(result);
      },
      error: err => this.notification.error(getApiErrorMessage(err, 'Không thể cập nhật đơn bán.')),
    });
  }
}
