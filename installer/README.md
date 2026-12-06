# Reviteer per-user installer

Build from a clean Windows x64 checkout with the repository's .NET SDK and Node.js, npm, and Inno Setup 6.7.3. The desktop ships as a framework-dependent app. User machines need the x64 .NET 10 Desktop Runtime and Microsoft Edge WebView2 Runtime. Revit supplies the runtime for its own add-ins.

Use API files from authorized Revit installations. Each reference directory must include both RevitAPI.dll and RevitAPIUI.dll and any dependencies required to compile against them. The installer excludes Autodesk API binaries.

| Revit release | Bridge target |
|---|---|
| 2025.0–2025.4 | net8.0-windows |
| 2025.5 and later 2025 updates | net10.0-windows |
| 2026.0–2026.4 | net8.0-windows |
| 2026.5 and later 2026 updates | net10.0-windows |
| 2027 | net10.0-windows |

Run the following in PowerShell from the repository root. Substitute the reference locations and release version.

~~~powershell
$apis = @{
    '2025/net8.0-windows'  = 'D:\RevitRefs\2025.4'
    '2025/net10.0-windows' = 'D:\RevitRefs\2025.5'
    '2026/net8.0-windows'  = 'D:\RevitRefs\2026.4'
    '2026/net10.0-windows' = 'D:\RevitRefs\2026.5'
    '2027/net10.0-windows' = 'C:\Program Files\Autodesk\Revit 2027'
}
.\installer\Build-Installer.ps1 -RevitApiDirectories $apis -Version 1.0.0 `
    -Compiler "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
~~~

The script prints the output path under artifacts/installer and checks that the setup executable is smaller than 120 MB.

## Verify the package

1. Run setup as a standard Windows user with Revit closed. Confirm it installs without UAC and the Start menu shortcut opens Reviteer Desktop.
2. Check for Reviteer.addin under %APPDATA%\Autodesk\Revit\Addins\<year> for each detected release. Check that the Assembly entry points to the installed bridge for that year and runtime, then launch each installed Revit and verify the add-in loads.
3. Cover 2025.4, 2025.5, 2026.4, 2026.5, and 2027, including a side-by-side install and a profile with no Addins directories. Setup reads the installed Revit executable version to select the runtime and creates the per-user manifest directory if needed. A stale directory alone cannot establish the runtime, so setup logs and skips unverifiable versions. Use /LOG to capture detection details.
4. Uninstall and verify that the Reviteer manifests are removed and unrelated add-ins are preserved. Repeat setup after updating Revit across a .5 boundary to verify the manifest points to the new runtime.

[Autodesk .NET 10 transition guidance](https://help.autodesk.com/view/RVT/2025/ENU/?caas=caas%2Fsfdcarticles%2Fsfdcarticles%2FRevit--Requirements-for-products-affected-by-the-Microsoft--NET-10-transition.html)

## Code signing (optional)

Set REVITEER_SIGN_THUMBPRINT to the SHA-1 thumbprint of a code-signing certificate in your certificate store before running the build script. The script then signs the Reviteer executables and DLLs, the setup, and the uninstaller (SignedUninstaller=yes) with SignTool and verifies the setup. Optional: REVITEER_SIGNTOOL (path to signtool.exe) and REVITEER_SIGN_TIMESTAMP_URL. Without the thumbprint the build warns and produces unsigned output. The certificate is not stored in this repository.

## Runtime check and upgrades

Setup detects the x64 .NET 10 Desktop Runtime and offers to open the download page when it is missing (silent installs only log it). Setup warns when Revit is running and uses Inno Setup CloseApplications to close apps that lock Reviteer files. Uninstall asks whether to delete %LOCALAPPDATA%\Reviteer (default No; silent uninstall keeps the data).
