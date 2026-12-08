# Adding a New EdgeKit Module

EdgeKit uses a dynamic plugin architecture powered by `EdgeKit.Core` and `.NET AssemblyLoadContext`.  
Adding a brand-new module (for example, `EdgeClipboard` or `EdgeWeather`) and publishing it to all users takes **4 steps**.

---

## 1. Create the Module Project

Create a new WPF Class Library under `src/Modules/EdgeMyModule/` referencing `EdgeKit.Core`:

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net8.0-windows</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <UseWPF>true</UseWPF>
    <AssemblyName>EdgeKit.Module.MyModule</AssemblyName>
    <Version>1.0.0</Version>
    <EnableDynamicLoading>true</EnableDynamicLoading>
  </PropertyGroup>

  <ItemGroup>
    <ProjectReference Include="..\..\EdgeKit.Core\EdgeKit.Core.csproj">
      <Private>false</Private>
      <ExcludeAssets>runtime</ExcludeAssets>
    </ProjectReference>
  </ItemGroup>

  <ItemGroup>
    <None Include="module.json" CopyToOutputDirectory="PreserveNewest" />
  </ItemGroup>
</Project>
```

> **Important:** Keep `<Private>false</Private>` and `<ExcludeAssets>runtime</ExcludeAssets>` on the `EdgeKit.Core` reference so the module shares the exact same `IEdgeModule` type identity as the host application.

---

## 2. Implement `IEdgeModule` and Add `module.json`

1. Create a public class implementing `EdgeKit.Core.IEdgeModule` (e.g., `MyModule : IEdgeModule`):
   - `Id`: Unique lowercase identifier (e.g., `"edge-clipboard"`)
   - `DropletStyle`: Fill color, icon color, and Segoe MDL2 Assets glyph for the right-edge liquid droplet dock
   - `CreatePaletteDictionary(AppTheme)` & `GetBaseColor(AppTheme)`: Per-module Dark and Light color palettes
   - `CreateView()`: Returns the WPF `UserControl` hosted inside `WidgetWindow`
   - `SetEnabled(bool)`: Starts or stops any background timers/services when toggled in Settings
   - `CreateSettingsSection()`: *(Optional)* Returns a custom WPF control rendered inside Settings
2. Add a `module.json` manifest in your module's root directory:
```json
{
  "id": "edge-clipboard",
  "name": "edgeClipboard",
  "version": "1.0.0",
  "entryAssembly": "EdgeKit.Module.Clipboard.dll"
}
```
3. Register the project in `EdgeKit.sln`:
```powershell
dotnet sln EdgeKit.sln add src\Modules\EdgeClipboard\EdgeKit.Module.Clipboard.csproj
```

---

## 3. Register the Module in `registry/modules.json`

Add an entry for your module under the `modules` array in `registry/modules.json`:

```json
{
  "id": "edge-clipboard",
  "name": "edgeClipboard",
  "version": "1.0.0",
  "iconGlyph": "\uE77F",
  "accentHex": "#6CE5B1",
  "descriptionTr": "Kopyalama geçmişini hızlıca yönetin.",
  "descriptionEn": "Manage your clipboard history effortlessly.",
  "packageUrl": "https://github.com/bisquvi/EdgeNotes/releases/latest/download/EdgeKit.Module.Clipboard.zip",
  "entryAssembly": "EdgeKit.Module.Clipboard.dll",
  "recommended": false
}
```

---

## 4. Tag and Publish

```powershell
git add .
git commit -m "feat: add edgeClipboard module"
git push origin main
git tag v2.1.0
git push origin v2.1.0
```

**What happens automatically:**
- `.github/workflows/release.yml` runs on Windows CI.
- `scripts/build-release.ps1` automatically discovers every `.csproj` inside `src/Modules/`, builds it cleanly, strips shared host DLLs, and packages `EdgeKit.Module.Clipboard.zip` into the GitHub Release.
- **Existing users** can immediately open **Settings → Available Modules** inside EdgeKit and download the new module in one click — without reinstalling EdgeKit.
- **New users** will automatically see the new module listed in the **EdgeKit Setup** installer wizard.
