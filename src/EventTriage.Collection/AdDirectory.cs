using System.DirectoryServices.AccountManagement;

namespace EventTriage.Collection;

/// <summary>Reads computer names from Active Directory for a multi-PC scan.</summary>
public static class AdDirectory
{
    /// <summary>
    /// Computers in an AD group, including nested groups. Returns DNS host names where AD has them.
    /// Needs the PC to be on the domain (or <paramref name="domain"/> to name a reachable one).
    /// </summary>
    public static IReadOnlyList<string> ComputersInGroup(string group, string? domain = null)
    {
        try
        {
            using var context = string.IsNullOrWhiteSpace(domain) ? new PrincipalContext(ContextType.Domain) : new PrincipalContext(ContextType.Domain, domain);
            using var principal = GroupPrincipal.FindByIdentity(context, group)
                ?? throw new AdLookupException($"AD group '{group}' was not found.");
            var names = new List<string>();
            foreach (var member in principal.GetMembers(recursive: true))
            {
                using (member)
                {
                    if (member is not ComputerPrincipal computer) continue;
                    var dns = Safe(() => computer.GetUnderlyingObject() is System.DirectoryServices.DirectoryEntry de
                        ? de.Properties["dNSHostName"]?.Value as string : null);
                    var name = !string.IsNullOrWhiteSpace(dns) ? dns! : (computer.Name ?? computer.SamAccountName?.TrimEnd('$'));
                    if (!string.IsNullOrWhiteSpace(name) && computer.Enabled != false) names.Add(name!);
                }
            }
            return names.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (PrincipalServerDownException ex)
        {
            throw new AdLookupException("Couldn't reach a domain controller. Run this on a domain-joined PC (or pass the domain name) with the network/VPN up.", ex);
        }
        catch (Exception ex) when (ex is PrincipalOperationException or MultipleMatchesException or System.Runtime.InteropServices.COMException)
        {
            throw new AdLookupException($"Couldn't read AD group '{group}': {ex.Message}", ex);
        }
    }

    private static T? Safe<T>(Func<T?> get)
    {
        try { return get(); }
        catch (Exception) { return default; }
    }
}

public sealed class AdLookupException(string message, Exception? inner = null) : Exception(message, inner);
