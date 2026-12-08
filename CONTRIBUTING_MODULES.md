# Yeni Modül Ekleme Rehberi (Adding a New EdgeKit Module)

EdgeKit tamamen dinamik plugin mimarisiyle çalışır. Yeni bir modül (ör. `EdgeClipboard` veya `EdgeWeather`) eklemek ve tüm kullanıcılara dağıtmak **4 adımda** tamamlanır.

---

## 1. Modül Projesini Oluştur

`src/Modules/EdgeYeniModul/` klasöründe `EdgeKit.Core` projesine referans veren bir WPF Class Library oluştur:

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net8.0-windows</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <UseWPF>true</UseWPF>
    <AssemblyName>EdgeKit.Module.YeniModul</AssemblyName>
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

> **Önemli:** `EdgeKit.Core` referansında `<Private>false</Private>` ve `<ExcludeAssets>runtime</ExcludeAssets>` bulunmalıdır; böylece host uygulama ile modül aynı `IEdgeModule` tipini paylaşır.

---

## 2. `IEdgeModule` ve `module.json` Ekle

1. Projene `IEdgeModule` arayüzünü uygulayan bir sınıf ekle (`YeniModulModule : IEdgeModule`).
   - `Id`: Benzersiz küçük harfli kimlik (ör. `"edge-clipboard"`)
   - `DropletStyle`: Sağ kenar damlacık rengi ve ikonu
   - `CreateView()`: Widget içinde gösterilecek `UserControl`
   - `SetEnabled(bool)`: Arka plan servislerini başlat/durdur
   - `CreateSettingsSection()`: İsteğe bağlı olarak Ayarlar ekranında görünecek modüle özel ayarlar
2. Proje köküne `module.json` ekle:
```json
{
  "id": "edge-clipboard",
  "name": "edgeClipboard",
  "version": "1.0.0",
  "entryAssembly": "EdgeKit.Module.Clipboard.dll"
}
```
3. Projeyi `EdgeKit.sln` içine ekle:
```powershell
dotnet sln EdgeKit.sln add src\Modules\EdgeClipboard\EdgeKit.Module.Clipboard.csproj
```

---

## 3. `registry/modules.json` Kataloğuna Kaydet

`registry/modules.json` dosyasındaki `modules` dizisine yeni modülün girişini ekle:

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

## 4. Tag At ve Yayınla

```powershell
git add .
git commit -m "feat: add edgeClipboard module"
git push origin main
git tag v2.1.0
git push origin v2.1.0
```

**Sonrasında ne olur?**
- `.github/workflows/release.yml` otomatik olarak çalışır.
- `scripts/build-release.ps1` `src/Modules/` altındaki **tüm** `.csproj` dosyalarını otomatik bulup derler ve `EdgeKit.Module.Clipboard.zip` olarak GitHub Release'e ekler.
- **Mevcut kullanıcılar:** EdgeKit'i güncellemeden **Ayarlar > İndirilebilir Modüller** kısmından yeni modülü anında görüp **İndir** diyebilir.
- **Yeni kullanıcılar:** Installer'ı açtıklarında yeni modülü otomatik olarak listede görür.
