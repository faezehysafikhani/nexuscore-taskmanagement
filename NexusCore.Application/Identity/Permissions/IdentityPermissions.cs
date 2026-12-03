namespace NexusCore.Application.Identity.Permissions;

public static class IdentityPermissions
{
    public const string UsersView = "users.view";
    public const string UsersCreate = "users.create";
    public const string UsersUpdate = "users.update";
    public const string UsersDelete = "users.delete";
    public const string UsersAssignRoles = "users.assign_roles";
    public const string UsersAssignPermissions = "users.assign_permissions";
    public const string UsersChangeStatus = "users.change_status";
    public const string RolesView = "roles.view";
    public const string RolesCreate = "roles.create";
    public const string RolesUpdate = "roles.update";
    public const string RolesAssignPermissions = "roles.assign_permissions";
    public const string PermissionsView = "permissions.view";
    public const string TenantsView = "tenants.view";
    public const string TenantsCreate = "tenants.create";

    /// <summary>
    /// Platform-wide administration: acting on users, roles, groups, settings and audit logs of
    /// organizations other than one's own. Everyone else is confined to their own organization.
    /// </summary>
    public const string TenantsManageAll = "tenants.manage_all";
    public const string AuditLogsView = "audit_logs.view";
    public const string SettingsView = "settings.view";
    public const string SettingsUpdate = "settings.update";
    public const string SmsSettingsView = "sms_settings.view";
    public const string SmsSettingsUpdate = "sms_settings.update";
    public const string SmsSettingsTest = "sms_settings.test";
    public const string LdapSettingsView = "ldap_settings.view";
    public const string LdapSettingsUpdate = "ldap_settings.update";
    public const string LdapSettingsTest = "ldap_settings.test";
    public const string SsoSettingsView = "sso_settings.view";

    /// <summary>See the sessions of other users in the organization (device, address, last activity, why a session ended).</summary>
    public const string SessionsView = "sessions.view";

    /// <summary>Close one session, or all the sessions, of another user.</summary>
    public const string SessionsRevoke = "sessions.revoke";

    /// <summary>The emergency button: end every session of the organization (needs the password and a reason).</summary>
    public const string SessionsRevokeAll = "sessions.revoke_all";

    public static IReadOnlyList<PermissionDefinition> All { get; } =
    [
        new(UsersView, "Identity", "مشاهده فهرست کاربران"),
        new(UsersCreate, "Identity", "افزودن کاربر جدید"),
        new(UsersUpdate, "Identity", "ویرایش اطلاعات کاربران"),
        new(UsersDelete, "Identity", "حذف کاربران"),
        new(UsersAssignRoles, "Identity", "تعیین نقش کاربران"),
        new(UsersAssignPermissions, "Identity", "تعیین دسترسی‌های مستقیم کاربران"),
        new(UsersChangeStatus, "Identity", "فعال و غیرفعال کردن حساب کاربران"),
        new(RolesView, "Identity", "مشاهده نقش‌ها"),
        new(RolesCreate, "Identity", "تعریف نقش جدید"),
        new(RolesUpdate, "Identity", "ویرایش نقش‌ها"),
        new(RolesAssignPermissions, "Identity", "تعیین دسترسی‌های هر نقش"),
        new(PermissionsView, "Identity", "مشاهده فهرست دسترسی‌ها"),
        new(TenantsView, "Platform", "مشاهده سازمان‌ها"),
        new(TenantsCreate, "Platform", "تعریف سازمان جدید"),
        new(TenantsManageAll, "Platform", "مدیریت همه سازمان‌ها (دسترسی فراسازمانی)"),
        new(AuditLogsView, "Platform", "مشاهده گزارش رویدادها و تاریخچه ورود"),
        new(SettingsView, "Platform", "مشاهده تنظیمات عمومی سامانه"),
        new(SettingsUpdate, "Platform", "ویرایش تنظیمات عمومی سامانه"),
        new(SmsSettingsView, "Platform", "مشاهده پنل پیامکی (تنظیمات و متن پیامک‌ها)"),
        new(SmsSettingsUpdate, "Platform", "ویرایش پنل پیامکی (تنظیمات و متن پیامک‌ها)"),
        new(SmsSettingsTest, "Platform", "ارسال پیامک آزمایشی"),
        new(LdapSettingsView, "Platform", "مشاهده تنظیمات اتصال به LDAP"),
        new(LdapSettingsUpdate, "Platform", "ویرایش تنظیمات اتصال به LDAP"),
        new(LdapSettingsTest, "Platform", "آزمایش اتصال به LDAP"),
        new(SsoSettingsView, "Platform", "مشاهده تنظیمات ورود یکپارچه (SSO)"),
        new(SessionsView, "Identity", "مشاهده نشست‌های کاربران"),
        new(SessionsRevoke, "Identity", "بستن نشست‌های کاربران"),
        new(SessionsRevokeAll, "Identity", "خاتمه‌ی اضطراری همه‌ی نشست‌های سازمان")
    ];
}

/// <summary>
/// Where a permission is decided. <see cref="Global"/> (the default, and what every permission was before this
/// existed) is held by a user or post for the whole organization and read from the signed-in user's grants.
/// <see cref="Project"/> is decided per project, by the module that owns projects; hosts without such a module
/// never see the difference. The scope is metadata of the catalogue only - it is not stored in the Permissions table.
/// </summary>
public enum PermissionScope
{
    Global = 0,
    Project = 1
}

/// <param name="Scope">Optional and <see cref="PermissionScope.Global"/> by default, so every existing definition is unchanged.</param>
/// <param name="AppliesToItemResponsible">For a project-scoped permission on one item of a project (an activity, a task): whoever is
/// responsible for that item may hold it there, through the project's "responsible" role. Off by default.</param>
public sealed record PermissionDefinition(
    string Name, string Module, string Description, PermissionScope Scope = PermissionScope.Global, bool AppliesToItemResponsible = false);
