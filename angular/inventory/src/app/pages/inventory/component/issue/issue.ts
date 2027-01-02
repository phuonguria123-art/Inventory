import { Component, DestroyRef, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormArray, FormBuilder, FormGroup, ReactiveFormsModule, Validators } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { ProductModel } from '../../../../core/models/features-models/product/product.model';
import { WarehouseModel } from '../../../../core/models/features-models/warehouse/warehouse.model';
import { NotificationService } from '../../../../core/services/notification.service';
import { ProductService } from '../../../product/service/product.service';
import { WarehouseService } from '../../../warehouse/service/warehouse.service';
import { InventoryService } from '../../service/inventory.service';
import { InventoryItemModel } from '../../../../core/models/features-models/inventory-item/inventory-item.model';
import { finalize, merge, Observable, Subject, takeUntil } from 'rxjs';
import { getApiErrorMessage } from '../../../../core/helpers/api-error.helper';
import { IssueInventoryModel } from '../../../../core/models/features-models/inventory/issue/issue-inventory.model';
import { DatePipe } from '@angular/common';
import { SalesOrderService, SalesOrderStatus } from '../../../sales-order/sales-order.service';
import { PermissionService } from '../../../../core/services/permission.service';

@Component({ imports: [ReactiveFormsModule, RouterLink, DatePipe], selector: 'app-issue', styleUrl: './issue.scss', templateUrl: './issue.html' })
export class Issue {
  private readonly fb = inject(FormBuilder);
  private readonly inventoryService = inject(InventoryService);
  private readonly salesOrders = inject(SalesOrderService);
  private readonly route = inject(ActivatedRoute);
  private readonly permissions = inject(PermissionService);
  private readonly warehouseService = inject(WarehouseService);
  private readonly productService = inject(ProductService);
  private readonly notification = inject(NotificationService);
  private readonly router = inject(Router);
  private readonly destroyRef = inject(DestroyRef);
  private readonly salesContextChanged = new Subject<void>();
  private manualProducts: FormGroup[] = [];
  private manualWarehouseId = '';
  readonly warehouses = signal<WarehouseModel[]>([]);
  readonly productOptions = signal<ProductModel[]>([]);
  readonly lotsByProduct = signal<Record<number, InventoryItemModel[]>>({});
  readonly isSubmitting = signal(false);
  readonly requestingSuggestion = signal<ReadonlySet<FormGroup>>(new Set());
  readonly issueMode = signal<'manual' | 'sales-order'>('manual');
  readonly salesOrderOptions = signal<{ id: string; code: string; customerName: string }[]>([]);
  readonly salesOrderId = signal('');
  readonly loadingSalesOrders = signal(false);
  readonly loadingSalesOrder = signal(false);
  readonly issueForm = this.fb.group({
    warehouseId: this.fb.nonNullable.control('', Validators.required),
    reference: this.fb.nonNullable.control('', Validators.maxLength(100)),
    notes: this.fb.nonNullable.control('', Validators.maxLength(500)),
    products: this.fb.array<FormGroup>([], Validators.minLength(1))
  });

  ngOnInit(): void {
    this.loadOptions();
    this.addProduct();
    const id = this.route.snapshot.queryParamMap.get('salesOrderId');
    const warehouseId = this.route.snapshot.queryParamMap.get('warehouseId');
    if (id && warehouseId && this.canIssueSalesOrder()) {
      this.issueForm.controls.warehouseId.setValue(warehouseId);
      this.setIssueMode('sales-order', id);
    }
  }

  canIssueSalesOrder(): boolean {
    return this.permissions.getGrantedPolicy('sales-order.read && sales-order.complete && inventory.issue');
  }
  get products(): FormArray<FormGroup> { return this.issueForm.controls.products; }
  getLots(i: number): FormArray<FormGroup> { return this.products.at(i).get('lots') as FormArray<FormGroup>; }
  createLotForm(batchNumber = '', quantity = 1): FormGroup { return this.fb.group({ batchNumber: [batchNumber, [Validators.required, Validators.maxLength(100)]], quantity: [quantity, [Validators.required, Validators.min(1), Validators.pattern(/^\d+$/)]] }); }
  createProductForm(): FormGroup { return this.fb.group({ productId: ['', Validators.required], requestedQuantity: this.fb.control<number | null>(null), lots: this.fb.array<FormGroup>([this.createLotForm()], Validators.minLength(1)) }); }
  addProduct(): void { this.products.push(this.createProductForm()); }
  addLot(i: number): void { this.getLots(i).push(this.createLotForm()); }
  removeProduct(i: number): void { if (this.products.length > 1) { this.products.removeAt(i); this.reindexLotOptions(i); } }
  removeLot(i: number, j: number): void { const lots = this.getLots(i); if (lots.length > 1) lots.removeAt(j); }

  isDuplicateProduct(i: number): boolean { const id = this.products.at(i).get('productId')?.value; return !!id && this.products.controls.some((p, x) => x !== i && p.get('productId')?.value === id); }
  isDuplicateLot(i: number, j: number): boolean { const lots = this.getLots(i); const batch = lots.at(j).get('batchNumber')?.value; return !!batch && lots.controls.some((l, x) => x !== j && l.get('batchNumber')?.value === batch); }
  isQuantityExceeded(i: number, j: number): boolean { const selected = this.getSelectedLot(i, j); const quantity = Number(this.getLots(i).at(j).get('quantity')?.value); return !!selected && quantity > selected.quantity; }

  onWarehouseChange(): void {
    if (this.issueMode() === 'sales-order') {
      this.resetSalesSelection();
      this.loadSalesOrderOptions();
      return;
    }
    this.lotsByProduct.set({});
    this.products.controls.forEach((_, index) => {
      this.clearSelectedLots(index);
      this.loadLots(index);
    });
  }

  setIssueMode(mode: 'manual' | 'sales-order', selectedOrderId?: string): void {
    if (this.issueMode() === mode || this.isSubmitting()) return;
    if (mode === 'sales-order' && !this.canIssueSalesOrder()) return;

    if (mode === 'sales-order') {
      this.manualProducts = [...this.products.controls];
      this.manualWarehouseId = this.issueForm.controls.warehouseId.value;
    }
    this.issueMode.set(mode);
    this.resetSalesSelection();

    if (mode === 'sales-order') {
      this.issueForm.controls.reference.disable();
      if (selectedOrderId) this.selectSalesOrder(selectedOrderId);
      this.loadSalesOrderOptions();
    } else {
      this.issueForm.controls.reference.enable();
      this.issueForm.controls.warehouseId.setValue(this.manualWarehouseId);
      for (const product of this.manualProducts) this.products.push(product);
      this.products.controls.forEach((_, index) => this.loadLots(index));
    }
  }

  private resetSalesSelection(): void {
    this.salesContextChanged.next();
    this.salesOrderId.set('');
    this.products.clear();
    this.lotsByProduct.set({});
  }

  private loadSalesOrderOptions(): void {
    this.salesOrderOptions.set([]);
    const warehouseId = this.issueForm.controls.warehouseId.value;
    if (!warehouseId) return;

    this.loadingSalesOrders.set(true);
    this.salesOrders.getConfirmedOrders(warehouseId).pipe(
      takeUntil(this.salesContextChanged),
      takeUntilDestroyed(this.destroyRef),
      finalize(() => this.loadingSalesOrders.set(false)),
    ).subscribe({
      next: orders => this.salesOrderOptions.set(orders),
      error: err => this.notification.error(getApiErrorMessage(err, 'Không thể tải danh sách đơn bán')),
    });
  }

  selectSalesOrder(id: string): void {
    if (this.isSubmitting()) return;
    this.resetSalesSelection();
    if (!id) return;
    this.salesOrderId.set(id);

    this.loadingSalesOrder.set(true);
    this.salesOrders.getOrder(id).pipe(
      takeUntil(this.salesContextChanged),
      takeUntilDestroyed(this.destroyRef),
      finalize(() => this.loadingSalesOrder.set(false)),
    ).subscribe({
      next: order => {
        if (order.status !== SalesOrderStatus.Confirmed || order.warehouseId !== this.issueForm.controls.warehouseId.value) {
          this.resetSalesSelection();
          this.loadSalesOrderOptions();
          this.notification.warning('Đơn bán đã đổi trạng thái hoặc không thuộc kho xuất.');
          return;
        }

        for (const line of order.lines) {
          const product = this.createProductForm();
          product.patchValue({ productId: line.productId, requestedQuantity: line.quantity });
          product.addControl('salesOrderDetailId', this.fb.nonNullable.control(line.id));
          product.addControl('productName', this.fb.nonNullable.control(line.productName));
          this.products.push(product);
          this.loadLots(this.products.length - 1);
          this.suggestLots(product);
        }
      },
      error: err => {
        this.salesOrderId.set('');
        this.notification.error(getApiErrorMessage(err, 'Không thể tải chi tiết đơn bán'));
      },
    });
  }

  isSalesLineQuantityMismatch(index: number): boolean {
    const product = this.products.at(index);
    const total = this.getLots(index).controls.reduce((sum, lot) => sum + Number(lot.get('quantity')?.value), 0);
    return this.issueMode() === 'sales-order' && total !== product.get('requestedQuantity')?.value;
  }

  onProductChange(productIndex: number): void {
    this.clearSelectedLots(productIndex);
    this.setLotOptions(productIndex, []);
    this.loadLots(productIndex);
  }

  getLotOptions(productIndex: number): InventoryItemModel[] {
    return this.lotsByProduct()[productIndex] ?? [];
  }

  getSelectedLot(productIndex: number, lotIndex: number): InventoryItemModel | undefined {
    const batchNumber = this.getLots(productIndex).at(lotIndex).get('batchNumber')?.value;
    return this.getLotOptions(productIndex).find((lot) => lot.batchNumber === batchNumber);
  }

  suggestLots(product: FormGroup): void {
    const warehouse = this.issueForm.controls.warehouseId;
    const productId = String(product.get('productId')?.value ?? '');
    const requestedQuantity = Number(product.get('requestedQuantity')?.value);
    if (!warehouse.value || !productId || this.requestingSuggestion().has(product) || this.isSubmitting()) return;
    if (!Number.isInteger(requestedQuantity) || requestedQuantity < 1 || requestedQuantity > 2_147_483_647) {
      this.notification.warning('Số lượng muốn xuất phải là số nguyên từ 1 đến 2.147.483.647.');
      return;
    }

    this.requestingSuggestion.update(current => new Set([...current, product]));
    const suggestion = this.issueMode() === 'sales-order'
      ? this.salesOrders.suggestLots(this.salesOrderId(), product.get('salesOrderDetailId')?.value)
      : this.inventoryService.suggestIssueLots(warehouse.value, productId, requestedQuantity);
    suggestion.pipe(
      takeUntil(merge(product.valueChanges, warehouse.valueChanges, this.salesContextChanged)),
      takeUntilDestroyed(this.destroyRef),
      finalize(() => this.requestingSuggestion.update(current => {
        const next = new Set(current);
        next.delete(product);
        return next;
      })),
    ).subscribe({
      next: ({ allocations, shortageQuantity }) => {
        const index = this.products.controls.indexOf(product);
        if (index < 0) return;

        if (allocations.length > 0) {
          const lots = this.getLots(index);
          lots.clear({ emitEvent: false });
          for (const allocation of allocations) {
            lots.push(this.createLotForm(allocation.batchNumber, allocation.quantity), { emitEvent: false });
          }
          if (allocations.some(allocation => !this.getLotOptions(index).some(lot => lot.batchNumber === allocation.batchNumber))) {
            this.loadLots(index);
          }
        }

        if (shortageQuantity > 0) {
          const suggestedQuantity = requestedQuantity - shortageQuantity;
          this.notification.warning(`Gợi ý được ${suggestedQuantity}/${requestedQuantity}, còn thiếu ${shortageQuantity}.`);
        }
      },
      error: err => this.notification.error(getApiErrorMessage(err, 'Không thể gợi ý lô xuất kho')),
    });
  }

  submit(): void {
    if (this.requestingSuggestion().size > 0 || this.isSubmitting() || this.loadingSalesOrder()) return;
    const businessInvalid = this.products.controls.some((_, i) => this.isDuplicateProduct(i) ||
      this.isSalesLineQuantityMismatch(i) ||
      this.getLots(i).controls.some((__, j) => this.isDuplicateLot(i, j) || this.isQuantityExceeded(i, j)));
    if (this.issueForm.invalid || !this.products.length || businessInvalid) { this.issueForm.markAllAsTouched(); this.notification.warning('Vui lòng kiểm tra sản phẩm, lô và số lượng xuất.'); return; }
    this.isSubmitting.set(true);
    const value = this.issueForm.getRawValue();
    const request: IssueInventoryModel = {
      warehouseId: value.warehouseId,
      reference: value.reference.trim() || undefined,
      notes: value.notes.trim() || undefined,
      products: value.products.map(product => ({
        productId: String(product['productId']),
        lots: (product['lots'] as Array<Record<string, unknown>>).map(lot => ({
          batchNumber: String(lot['batchNumber']).trim(),
          quantity: Number(lot['quantity']),
        })),
      })),
    };
    const submission: Observable<unknown> = this.issueMode() === 'sales-order'
      ? this.salesOrders.complete(this.salesOrderId(), {
          notes: request.notes,
          lines: request.products.map((product, index) => ({
            salesOrderDetailId: String(value.products[index]['salesOrderDetailId']),
            lots: product.lots,
          })),
        })
      : this.inventoryService.issue(request);
    submission.pipe(finalize(() => this.isSubmitting.set(false))).subscribe({
      next: () => {
        this.notification.success('Xuất kho thành công');
        const orderId = this.salesOrderId();
        this.router.navigate(orderId ? ['/sales-orders', orderId] : ['/inventory']);
      },
      error: err => this.notification.error(getApiErrorMessage(err, 'Không thể xuất kho')),
    });
  }
  private loadOptions(): void { this.warehouseService.getList().subscribe({ next: (data) => this.warehouses.set(data) }); this.productService.getProducts(1, 100).subscribe({ next: (data) => this.productOptions.set(data.items) }); }

  private loadLots(productIndex: number): void {
    const warehouseId = this.issueForm.controls.warehouseId.value;
    const product = this.products.at(productIndex);
    const productId = product?.get('productId')?.value;
    if (!warehouseId || !productId || !product) return;

    this.inventoryService.getListLots(warehouseId, productId).pipe(
      takeUntil(this.salesContextChanged),
      takeUntilDestroyed(this.destroyRef),
    ).subscribe({
      next: (lots) => {
        const currentIndex = this.products.controls.indexOf(product);
        if (currentIndex < 0 || warehouseId !== this.issueForm.controls.warehouseId.value ||
            productId !== product.get('productId')?.value) return;
        const today = new Date();
        today.setHours(0, 0, 0, 0);
        this.setLotOptions(currentIndex, lots.filter((lot) =>
          lot.quantity > 0 && (!lot.expiryDate || (this.issueMode() === 'manual'
            ? new Date(lot.expiryDate) >= today
            : Date.parse(/Z$|[+-]\d{2}:\d{2}$/i.test(lot.expiryDate) ? lot.expiryDate : lot.expiryDate + 'Z') > Date.now()))
        ));
      },
      error: () => this.notification.error('Không thể tải danh sách lô của sản phẩm'),
    });
  }

  private clearSelectedLots(productIndex: number): void {
    this.getLots(productIndex).controls.forEach((lot) => lot.get('batchNumber')?.setValue(''));
  }

  private setLotOptions(productIndex: number, lots: InventoryItemModel[]): void {
    this.lotsByProduct.update((current) => ({ ...current, [productIndex]: lots }));
  }

  private reindexLotOptions(removedIndex: number): void {
    const next: Record<number, InventoryItemModel[]> = {};
    Object.entries(this.lotsByProduct()).forEach(([key, value]) => {
      const index = Number(key);
      if (index < removedIndex) next[index] = value;
      if (index > removedIndex) next[index - 1] = value;
    });
    this.lotsByProduct.set(next);
  }
}
