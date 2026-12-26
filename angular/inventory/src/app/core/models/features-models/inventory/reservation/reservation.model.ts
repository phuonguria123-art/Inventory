import { ReserveProductModel } from "./reserve-product.model";

export class ReservationInventoryModel {
    warehouseId!: string;
    expiresAt?: string | null;
    products!: ReserveProductModel[];
}

export interface CreateReservationResultModel {
    code: string;
    createdAt: string;
    expiresAt?: string | null;
    items: ReservationItemModel[];
}

export interface ReservationItemModel {
    reservationId: string;
    warehouseId: string;
    productId: string;
    quantity: number;
    status: number;
}
