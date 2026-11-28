namespace Raider.Core.Services;

using Raider.Core.Models;

/// <summary>
/// Gives every logged-in player an Account, so an Instance always runs the Account of whoever is logged in there.
/// </summary>
public static class AccountLinker
{
    /// <summary>
    /// Makes sure each Instance's logged-in player has an Account and points the Instance at it.
    /// A player with no Account takes over an Account that isn't linked to any player yet and has the same name
    /// (keeping its Routine), otherwise gets a new Account with the default Routine.
    /// </summary>
    /// <returns>The Accounts after linking, the Instances with their AccountId set, and whether any Account changed.</returns>
    public static (IReadOnlyList<Account> Accounts, IReadOnlyList<Instance> Instances, bool AccountsChanged) Link(
        IReadOnlyList<Account> accounts,
        IReadOnlyList<Instance> instances)
    {
        var updated = accounts.ToList();
        var changed = false;
        var linked = new List<Instance>(instances.Count);

        foreach (var instance in instances)
        {
            if (instance.GameUserId == null)
            {
                linked.Add(instance with { AccountId = null });
                continue;
            }

            var account = updated.FirstOrDefault(a => a.GameUserId == instance.GameUserId);
            if (account == null)
            {
                var name = string.IsNullOrWhiteSpace(instance.PlayerName) ? $"Player {instance.GameUserId}" : instance.PlayerName;
                var unlinked = updated.FirstOrDefault(a =>
                    a.GameUserId == null && string.Equals(a.DisplayName, name, StringComparison.OrdinalIgnoreCase));

                if (unlinked != null)
                {
                    account = unlinked with { GameUserId = instance.GameUserId };
                    updated[updated.IndexOf(unlinked)] = account;
                }
                else
                {
                    account = new Account(
                        Guid.NewGuid().ToString("N")[..12],
                        PlariumLogin: string.Empty,
                        DisplayName: name,
                        Routine.Default(),
                        instance.GameUserId);
                    updated.Add(account);
                }

                changed = true;
            }

            linked.Add(instance with { AccountId = account.Id });
        }

        return (updated, linked, changed);
    }
}
