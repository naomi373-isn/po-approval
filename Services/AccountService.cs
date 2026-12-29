using Microsoft.AspNetCore.Identity;
using PoApproval.Data;
using PoApproval.Models;
using PoApproval.Security;

namespace PoApproval.Services;

// Accounts: sign in, passwords, and what admins can do to accounts. Every change is written to the audit log.
// Passwords, lockout and sign-in cookies are handled by ASP.NET Core Identity (UserManager / SignInManager).
//
// Strict rules:
//  - 5 wrong passwords in a row lock the account for 15 minutes (Identity lockout).
//  - New accounts and reset passwords get a temporary password that must be changed at first sign-in.
//  - Changing someone's role, admin rights, password or status ends all their open sessions (security stamp).
//  - Only one active person can hold each approving role (one manager per department, one finance manager, one director),
//    so every task has exactly one owner. Open tasks move automatically when a role changes hands.
//  - Admins can't remove their own admin rights, suspend or remove themselves, and the last admin can't be removed.
//  - The Director always has admin rights.
//  - People are never deleted: "Removed" keeps their history and can be restored.
public class AccountService
{
    private readonly DataStore _store;
    private readonly WorkflowService _workflow;
    private readonly UserManager<User> _users;
    private readonly SignInManager<User> _signIn;

    public AccountService(DataStore store, WorkflowService workflow, UserManager<User> users, SignInManager<User> signIn)
    {
        _store = store;
        _workflow = workflow;
        _users = users;
        _signIn = signIn;
    }

    // ---------- Sign in ----------
    // Signs the person in (sets the cookie), or throws with a message that never says WHICH part was wrong.
    public async Task<User> SignInAsync(string? email, string? password)
    {
        email = (email ?? "").Trim();
        const string wrong = "The email or password is not correct.";

        var user = email.Length == 0 ? null : await _users.FindByEmailAsync(email);
        if (user == null)
        {
            Audit(null, "Sign-in failed", $"Unknown email: {email}");
            throw new WorkflowException(wrong);
        }
        if (await _users.IsLockedOutAsync(user))
        {
            Audit(user, "Sign-in blocked", "Account is locked");
            throw new WorkflowException($"This account is locked after too many wrong passwords. Try again after {user.LockedUntil:HH:mm}, or ask an admin to unlock it.");
        }

        // Checks the password; a wrong one counts towards the lockout.
        var check = await _signIn.CheckPasswordSignInAsync(user, password ?? "", lockoutOnFailure: true);
        _store.Refresh();
        if (check.IsLockedOut)
        {
            user = await _users.FindByIdAsync(user.Id.ToString()) ?? user;
            Audit(user, "Account locked", $"{_users.Options.Lockout.MaxFailedAccessAttempts} wrong passwords in a row. Locked until {user.LockedUntil:HH:mm}.");
            throw new WorkflowException($"Too many wrong passwords. This account is locked until {user.LockedUntil:HH:mm}.");
        }
        if (!check.Succeeded)
        {
            var failed = await _users.GetAccessFailedCountAsync(user);
            Audit(user, "Sign-in failed", $"Wrong password ({failed} of {_users.Options.Lockout.MaxFailedAccessAttempts})");
            throw new WorkflowException(wrong);
        }
        if (user.Status == AccountStatus.Suspended)
        {
            Audit(user, "Sign-in blocked", "Account is suspended");
            throw new WorkflowException("This account is suspended" + (user.SuspendedUntil is { } until ? $" until {until:d MMM yyyy}" : "") + ". Ask an admin if you need access.");
        }
        if (user.Status == AccountStatus.Removed)
        {
            Audit(user, "Sign-in blocked", "Account was removed from the system");
            throw new WorkflowException("This account is no longer part of the system. Ask an admin.");
        }

        user.LastSignInAt = DateTime.Now;
        await _users.UpdateAsync(user);
        await _signIn.SignInAsync(user, isPersistent: false);
        _store.Refresh();
        Audit(user, "Signed in", "");
        return user;
    }

    public async Task SignOutAsync(User? user)
    {
        if (user != null) Audit(user, "Signed out", "");
        await _signIn.SignOutAsync();
    }

    // ---------- Own password ----------
    public async Task ChangePasswordAsync(User me, string? current, string? next, string? confirm)
    {
        if (next != confirm) throw new WorkflowException("The new passwords don’t match.");
        if (PasswordRules.Weakness(next) is { } weak) throw new WorkflowException(weak);
        if (current == next) throw new WorkflowException("The new password must be different from the old one.");

        var user = await _users.FindByIdAsync(me.Id.ToString()) ?? throw new WorkflowException("Account not found.");
        if (!await _users.CheckPasswordAsync(user, current ?? "")) throw new WorkflowException("Your current password is not correct.");

        var result = await _users.ChangePasswordAsync(user, current!, next!);   // also changes the security stamp: other sessions end
        if (!result.Succeeded) throw new WorkflowException(Describe(result));
        user.MustChangePassword = false;
        await _users.UpdateAsync(user);
        await _signIn.RefreshSignInAsync(user);   // keep THIS session signed in
        _store.Refresh();
        Audit(user, "Password changed", "Changed own password");
    }

    // ---------- Admin: accounts ----------
    public async Task<(User User, string TempPassword)> CreateAsync(User admin, string? name, string? email, Role role, string? department, bool makeAdmin)
    {
        RequireAdmin(admin);
        name = (name ?? "").Trim();
        email = (email ?? "").Trim().ToLowerInvariant();
        if (name.Length < 2) throw new WorkflowException("Enter the person’s full name.");
        if (!email.Contains('@') || !email.Contains('.')) throw new WorkflowException("Enter a valid email address.");
        department = role == Role.DepartmentManager ? department : null;
        if (role == Role.DepartmentManager && !Departments.All.Contains(department)) throw new WorkflowException("Choose the department this manager runs.");

        _store.Read(d =>
        {
            if (d.Users.FirstOrDefault(u => string.Equals(u.Email, email, StringComparison.OrdinalIgnoreCase)) is { } existing)
                throw new WorkflowException(existing.Status == AccountStatus.Removed
                    ? $"{existing.Name} used this email before and was removed. Restore that account instead (Users › show removed), so their history stays together."
                    : "There is already an account with this email.");
            CheckRoleIsFree(d, role, department, exceptUserId: null);
            return 0;
        });

        var temp = PasswordRules.Temporary();
        var user = new User { Name = name, Email = email, UserName = email, Role = role, Department = department, IsAdmin = makeAdmin, MustChangePassword = true };
        var result = await _users.CreateAsync(user, temp);   // Identity hashes the password
        if (!result.Succeeded) throw new WorkflowException(Describe(result));
        _store.Refresh();

        _store.Write(d =>
        {
            DataStore.Log(d, admin, "Account created", $"{user.Name} <{user.Email}> as {user.RoleText}{(makeAdmin ? ", admin" : "")}");
            if (makeAdmin) NotifyAdmins(d, $"{user.Name} was made an admin", $"{admin.Name} created an admin account for {user.Name} <{user.Email}>.");
            _workflow.ReassignOpenOrders(d);
            return 0;
        });
        return (user, temp);
    }

    public void ChangeRole(User admin, int userId, Role role, string? department)
    {
        RequireAdmin(admin);
        department = role == Role.DepartmentManager ? department : null;
        if (role == Role.DepartmentManager && !Departments.All.Contains(department)) throw new WorkflowException("Choose the department this manager runs.");

        _store.Write(d =>
        {
            var user = Find(d, userId);
            if (user.Role == role && user.Department == department) throw new WorkflowException("Nothing changed.");
            CheckRoleIsFree(d, role, department, exceptUserId: user.Id);
            if (user.Role == Role.Director && role != Role.Director && !user.IsAdmin && AdminCount(d) <= 1)
                throw new WorkflowException("This would leave the system with no admin. Make someone else an admin first.");
            var old = user.RoleText;
            user.Role = role;
            user.Department = department;
            EndSessions(user);
            DataStore.Log(d, admin, "Role changed", $"{user.Name}: {old} → {user.RoleText}");
            var moved = _workflow.ReassignOpenOrders(d);
            if (moved > 0) DataStore.Log(d, admin, "Tasks moved", $"{moved} open task(s) moved to the new role holder(s)");
            return 0;
        });
    }

    public void SetAdmin(User admin, int userId, bool makeAdmin)
    {
        RequireAdmin(admin);
        _store.Write(d =>
        {
            var user = Find(d, userId);
            if (user.IsAdmin == makeAdmin) throw new WorkflowException(makeAdmin ? $"{user.Name} is already an admin." : $"{user.Name} is not an admin.");
            if (!makeAdmin && user.Id == admin.Id) throw new WorkflowException("You can’t remove your own admin rights. Ask another admin.");
            if (!makeAdmin && user.Role == Role.Director) throw new WorkflowException("The Director always has admin rights. Change their role first if they should not.");
            if (!makeAdmin && AdminCount(d) <= 1) throw new WorkflowException("There must always be at least one admin.");
            if (makeAdmin && !user.IsActive) throw new WorkflowException("Reactivate the account first.");

            user.IsAdmin = makeAdmin;
            EndSessions(user);
            DataStore.Log(d, admin, makeAdmin ? "Admin rights given" : "Admin rights removed", user.Name);
            NotifyAdmins(d, makeAdmin ? $"{user.Name} is now an admin" : $"{user.Name} is no longer an admin",
                $"{admin.Name} {(makeAdmin ? "gave admin rights to" : "removed admin rights from")} {user.Name}.");
            return 0;
        });
    }

    // Suspend (e.g. on leave), remove from the system, or reactivate. Nothing is ever deleted: history stays.
    public void SetStatus(User admin, int userId, AccountStatus status, string? reason, DateTime? until)
    {
        RequireAdmin(admin);
        reason = (reason ?? "").Trim();
        _store.Write(d =>
        {
            var user = Find(d, userId);
            if (user.Status == status) throw new WorkflowException($"{user.Name} is already {user.StatusText.ToLowerInvariant()}.");
            if (status != AccountStatus.Active)
            {
                if (user.Id == admin.Id) throw new WorkflowException("You can’t suspend or remove your own account. Ask another admin.");
                if (user.HasAdminRights && AdminCount(d) <= 1) throw new WorkflowException("This is the only admin. Make someone else an admin first.");
                if (reason.Length < 3) throw new WorkflowException(status == AccountStatus.Suspended ? "Give a reason for the suspension, e.g. “On leave”." : "Give a reason for removing this person.");
                if (status == AccountStatus.Suspended && until is { } u && u.Date <= DateTime.Today) throw new WorkflowException("The return date must be in the future.");
            }
            else
            {
                CheckRoleIsFree(d, user.Role, user.Department, exceptUserId: user.Id);
            }

            var before = user.StatusText;
            user.Status = status;
            user.StatusReason = status == AccountStatus.Active ? null : reason;
            user.SuspendedUntil = status == AccountStatus.Suspended ? until?.Date : null;
            user.StatusChangedAt = DateTime.Now;
            user.StatusChangedBy = admin.Name;
            if (status == AccountStatus.Removed) user.IsAdmin = false;   // a removed person keeps no extra rights
            EndSessions(user);                                             // signed out everywhere at once

            var action = status switch { AccountStatus.Suspended => "Account suspended", AccountStatus.Removed => "Removed from the system", _ => "Account reactivated" };
            DataStore.Log(d, admin, action, $"{user.Name} ({before} → {user.StatusText}){(reason.Length > 0 ? ". Reason: " + reason : "")}");
            NotifyAdmins(d, $"{action}: {user.Name}", $"{admin.Name}: {action.ToLowerInvariant()} for {user.Name}.{(reason.Length > 0 ? "\nReason: " + reason : "")}");
            var moved = _workflow.ReassignOpenOrders(d);
            if (moved > 0) DataStore.Log(d, admin, "Tasks moved", $"{moved} open task(s) moved because {user.Name}’s status changed");
            return 0;
        });
    }

    public async Task<string> ResetPasswordAsync(User admin, int userId)
    {
        RequireAdmin(admin);
        var user = await _users.FindByIdAsync(userId.ToString()) ?? throw new WorkflowException("Account not found.");
        var temp = PasswordRules.Temporary();

        await Check(_users.RemovePasswordAsync(user));
        await Check(_users.AddPasswordAsync(user, temp));
        await Check(_users.SetLockoutEndDateAsync(user, null));
        await Check(_users.ResetAccessFailedCountAsync(user));
        user.MustChangePassword = true;
        await Check(_users.UpdateAsync(user));
        await Check(_users.UpdateSecurityStampAsync(user));   // signed out everywhere
        _store.Refresh();
        Audit(admin, "Password reset", $"{user.Name} must choose a new password at next sign-in");
        return temp;
    }

    public async Task UnlockAsync(User admin, int userId)
    {
        RequireAdmin(admin);
        var user = await _users.FindByIdAsync(userId.ToString()) ?? throw new WorkflowException("Account not found.");
        if (!await _users.IsLockedOutAsync(user)) throw new WorkflowException("This account is not locked.");
        await Check(_users.SetLockoutEndDateAsync(user, null));
        await Check(_users.ResetAccessFailedCountAsync(user));
        _store.Refresh();
        Audit(admin, "Account unlocked", user.Name);
    }

    // ---------- Helpers ----------
    private void Audit(User? by, string action, string details) =>
        _store.Write(d => { DataStore.Log(d, by, action, details); return 0; });

    // A new security stamp: Identity ends every open session of this person on their next request.
    private static void EndSessions(User user)
    {
        user.SecurityStamp = Guid.NewGuid().ToString("N");
        user.ConcurrencyStamp = Guid.NewGuid().ToString();
    }

    private static async Task Check(Task<IdentityResult> action)
    {
        var result = await action;
        if (!result.Succeeded) throw new WorkflowException(Describe(result));
    }

    private static string Describe(IdentityResult result) => string.Join(" ", result.Errors.Select(e => e.Description));

    private static void RequireAdmin(User u)
    {
        if (!Permissions.CanManagePeople(u)) throw new WorkflowException("Only an admin can do this.");
    }

    private static int AdminCount(AppData d) => d.Users.Count(u => u.HasAdminRights);

    private static User Find(AppData d, int id) => d.Users.FirstOrDefault(u => u.Id == id) ?? throw new WorkflowException("Account not found.");

    // One active holder per approving role, so each task has exactly one owner.
    private static void CheckRoleIsFree(AppData d, Role role, string? department, int? exceptUserId)
    {
        if (role == Role.Requester) return;
        var holder = d.Users.FirstOrDefault(u => u.IsActive && u.Id != exceptUserId && u.Role == role && (role != Role.DepartmentManager || u.Department == department));
        if (holder != null)
        {
            var label = role == Role.DepartmentManager ? $"{department} department manager" : role == Role.FinanceManager ? "finance manager" : "director";
            throw new WorkflowException($"{holder.Name} is already the {label}. Change their role first, so each task has only one owner.");
        }
    }

    private static void NotifyAdmins(AppData d, string subject, string body)
    {
        foreach (var a in d.Users.Where(u => u.HasAdminRights))
            d.Notifications.Add(new Notification { Id = d.NextNotificationId++, ToUserId = a.Id, To = a.Email ?? "", Subject = subject, Body = $"Dear {a.Name},\n\n{body}" });
    }
}
