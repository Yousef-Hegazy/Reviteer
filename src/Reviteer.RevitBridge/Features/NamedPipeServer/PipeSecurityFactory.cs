using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Reviteer.RevitBridge.Features.NamedPipeServer;

/// <summary>
/// Constructs Windows Named Pipe ACL security restricted strictly to the current user SID (SEC-02).
/// </summary>
[SupportedOSPlatform("windows")]
public static class PipeSecurityFactory
{
    /// <summary>
    /// Creates a protected <see cref="PipeSecurity"/> granting access only to the specified or current Windows user SID.
    /// </summary>
    public static PipeSecurity CreateCurrentUserPipeSecurity(SecurityIdentifier? userSid = null)
    {
        var sid = userSid ?? WindowsIdentity.GetCurrent().User
            ?? throw new InvalidOperationException("Unable to resolve the current Windows user SID.");

        var security = new PipeSecurity();
        security.SetOwner(sid);
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new PipeAccessRule(
            sid,
            PipeAccessRights.FullControl,
            AccessControlType.Allow));

        return security;
    }
}
