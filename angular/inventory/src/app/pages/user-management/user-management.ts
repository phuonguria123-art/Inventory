import { Component, inject, signal } from '@angular/core';
import { finalize, forkJoin, map } from 'rxjs';
import { getApiErrorMessage } from '../../core/helpers/api-error.helper';
import { PermissionModel } from '../../core/models/user/permission.model';
import { RoleModel } from '../../core/models/user/role.model';
import { UserProfile } from '../../core/models/user/userProfile.model';
import { NotificationService } from '../../core/services/notification.service';
import { PermissionService } from '../../core/services/permission.service';
import { UserService } from '../../core/services/user.service';

@Component({
  selector: 'app-user-management',
  templateUrl: './user-management.html',
  styleUrl: './user-management.scss',
})
export class UserManagement {
  private readonly userService = inject(UserService);
  private readonly notification = inject(NotificationService);
  private readonly permissionService = inject(PermissionService);

  readonly users = signal<UserProfile[]>([]);
  readonly roles = signal<RoleModel[]>([]);
  readonly selectedUser = signal<UserProfile | null>(null);
  readonly selectedRoleIds = signal<Set<string>>(new Set());
  readonly isLoading = signal(false);
  readonly isSaving = signal(false);

  ngOnInit(): void {
    this.loadData();
  }

  loadData(): void {
    this.isLoading.set(true);
    const dataRequest = this.canManageRoles()
      ? forkJoin({
          users: this.userService.getUsers(),
          roles: this.userService.getRoles(),
        })
      : this.userService.getUsers().pipe(
          map((users) => ({ users, roles: [] as RoleModel[] }))
        );

    dataRequest
      .pipe(finalize(() => this.isLoading.set(false)))
      .subscribe({
        next: ({ users, roles }) => {
          this.users.set(users);
          this.roles.set(roles);
        },
        error: (error: unknown) => this.notification.error(
          getApiErrorMessage(error, 'Không thể tải danh sách người dùng và vai trò.')
        ),
      });
  }

  canManageRoles(): boolean {
    return this.permissionService.getGrantedPolicy('role.manage');
  }

  openRoleDialog(user: UserProfile): void {
    if (!this.canManageRoles()) return;
    this.selectedUser.set(user);
    this.selectedRoleIds.set(new Set(user.roles.map((role) => role.id)));
  }

  closeRoleDialog(): void {
    if (this.isSaving()) return;
    this.selectedUser.set(null);
    this.selectedRoleIds.set(new Set());
  }

  isRoleSelected(roleId: string): boolean {
    return this.selectedRoleIds().has(roleId);
  }

  toggleRole(roleId: string, checked: boolean): void {
    const roleIds = new Set(this.selectedRoleIds());
    checked ? roleIds.add(roleId) : roleIds.delete(roleId);
    this.selectedRoleIds.set(roleIds);
  }

  selectedPermissions(): PermissionModel[] {
    const selectedIds = this.selectedRoleIds();
    const permissions = this.roles()
      .filter((role) => selectedIds.has(role.id))
      .flatMap((role) => role.permissions ?? []);

    return Array.from(
      new Map(permissions.map((permission) => [permission.code, permission])).values()
    ).sort((first, second) => first.code.localeCompare(second.code));
  }

  saveRoles(): void {
    const user = this.selectedUser();
    const roleIds = Array.from(this.selectedRoleIds());
    if (!user || this.isSaving()) return;

    if (roleIds.length === 0) {
      this.notification.warning('Người dùng phải có ít nhất một vai trò.');
      return;
    }

    this.isSaving.set(true);
    this.userService.updateUserRoles(user.id, roleIds)
      .pipe(finalize(() => this.isSaving.set(false)))
      .subscribe({
        next: () => {
          const selectedRoles = this.roles().filter((role) => roleIds.includes(role.id));
          this.users.update((users) => users.map((item) =>
            item.id === user.id ? { ...item, roles: selectedRoles } : item
          ));
          this.notification.success('Cập nhật vai trò người dùng thành công.');
          this.selectedUser.set(null);
          this.selectedRoleIds.set(new Set());
        },
        error: (error: unknown) => this.notification.error(
          getApiErrorMessage(error, 'Không thể cập nhật vai trò người dùng.')
        ),
      });
  }
}
