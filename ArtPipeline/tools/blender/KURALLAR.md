# Rescue Team — Blender asset kuralları

Her build/verify işinde geçerli sabit kurallar. Brief'ler bu dosyaya atıf yapar, kuralları tekrar yazmaz.
Brief'teki kullanıcı kararı bu dosyayla çelişirse brief geçerlidir.

## Çalıştırma
- Blender: `"C:/Program Files/Blender Foundation/Blender 5.2/blender.exe" -b --factory-startup --python-exit-code 1 --python tools/blender/<betik>.py -- [--no-render] [--round N]`
- Repo kökünden çalıştır. Yolları `Path(__file__).resolve().parents[2]` ile kur (göreli yol başka klasöre yazar).
- Blender Python hatasında bile exit 0 döner. `--python-exit-code 1` şart. Başarıda son satır `BUILD OK` / `VERIFY OK`, hatada `... FAILED` ve exit 1.
- Komut satırında Cycles CPU kullanır. GPU gerekiyorsa `C:/Users/W11/Desktop/Center/araclar/uzak/blender-gpu.py` (OptiX, RTX 5080).

## Birim, eksen, pivot
- 1 birim = 1 m, Z yukarı. Araç ve karakterin önü −Y.
- Unity'ye geçişte Blender (x, y, z) → Unity (−x, z, −y). Blender'da −Y'ye bakan obje Unity'de 180° yaw ister.
- Pivot: yerde duran objede tabanın ortası. Dönen parça kendi ekseninde (tekerlek aksta, kapı menteşede). Hareketli parça ayrı obje.
- Unity işaretleri boş obje: `PlayerSpawn`, `TowPoint`, `Seat_01…`, `PatientSlot_01`, `CableStart`.
- Elde taşınan prop'un tutma noktaları boş obje `Grip_L` / `Grip_R` (tek elle taşınan: yalnızca `Grip_R`); konumlar meta'ya da yazılır (örnek `build_rope_coil.py`).

## İsim ve klasör
- `SM_` statik mesh, `SK_` rig'li mesh, `M_` materyal. Parça: `SM_<Asset>_<Parça>` (ör. `SM_Minivan_Door_FL`).
- Kaynak: `tools/blender/build_<asset>.py`, `verify_<asset>.py`. Referans: `ArtSource/<Asset>/references/NN_ad.jpg`.
- Çıktı: `Export/<Asset>/` → `*.fbx`, `<asset>_meta.json`, `stats.json`, `renders/round_NN/`. Elde taşınan küçük prop'lar `Export/Props/<Asset>/`.
- Örnek betik: karakter/NPC → `build_thief.py`, `build_villagers_b.py`; araç → `build_towtruck.py`; el prop'u → `build_rope_coil.py`; mekân → `build_bolum1_ucurum.py`.
- Yerleşim büyük asset'i mekân FBX'ine gömmez; `markers.json` içine yazılır.

## Renk ve materyal
- Oyun projesi **Linear URP**. Hex → normal yolla lineer Base Color. sRGB düzeltmesi yapma (renk iki kez gamma'lanıp solar). Kabul: ΔE < 2.
- Düz renkli Principled, texture yok. Desen = ayrı materyalli büyük düz yüzeyler. Metal olmayan yüzeyde `Specular IOR Level` 0.2–0.25.
- Cam iki yüzlü olur (tek yüzlü cam dışarıdan görünmez).

## FBX export
`axis_forward='-Z', axis_up='Y', apply_scale_options='FBX_SCALE_ALL', add_leaf_bones=False, mesh_smooth_type='FACE', use_mesh_modifiers=False, use_custom_props=True`
Statikte `object_types={'EMPTY','MESH'}`, `bake_anim=False`. Rig'lide `{'ARMATURE','MESH'}`. Animasyon 30 fps; FBX import sahne fps'ini değiştirir, export'tan önce 30'a geri al.

## Bütçe (üçgen)
Karakter 5k–10k (NPC 5k–8k) · obje 1k–3k · binek 3–5k · kamyon/pickup 5–8k · minibüs 4–7k · ambulans/çekici 6–9k · mekân oynanabilir alan ≤60k, arka plan ≤30k. Tripo/Meshy "face" quad olabilir: 1 quad = 2 üçgen.

## Karakter
- Ortak iskelet: 31 kemik, `mixamorig:` önekli, adlar ve hiyerarşi `Export/RescueCrew/SK_RescueCrew_Blue.fbx` ile aynı. Bind T-poz. Boy 1.50 ± 0.03 m, taban z = 0.
- NPC'ler yeni iskelet kurmaz; mevcut tabandan (hasta/köylü betikleri) kıyafet ve renk varyantı türetilir.
- Vertex başına 1–4 kemik, ağırlık toplamı 1. Rijit aksesuar tek kemiğe bağlanır. Ağırlık bantları sabit koordinata değil oranlara bağlı olur.
- Yakın kabuklar (paça/bot, yaka/gövde) arasında ≥3 mm boşluk ya da tek loft (yoksa z-fighting).
- Gövdeye uygulanan deformasyon ayrı kabuklara (kafa) uygulanmaz.

## İçerik kuralları (kullanıcı)
- Stil: low poly, düz gölgeli, tıknaz ve sevimli. Promptta oyun/marka adı yok.
- Kültüre veya dine özgü giysi yok (başörtüsü, takke, şalvar). Yaş; saç, gözlük ve kıyafetle anlatılır.
- Kan ve yara yok; bandaj ve askı yeterli. Araç ve levhalarda yazı ve amblem yok.
- Brief'te olmayan aksesuar veya özellik ekleme.
- Gemini/konsept görseli ölçü kaynağı değildir: ölçü brief'teki tablodan gelir, görsel yalnızca stil içindir.

## Determinizm ve hash
- Build geometri düzeyinde deterministik: iki ardışık build aynı `geometry_sha256` verir (köşeler yuvarlanır, sonra SHA256).
- Kaynak hash'inden önce `\r\n` → `\n` (autocrlf yüzünden).
- `stats.json`'u yalnızca build yazar: `geometry_sha256`, `source_sha256`, `fbx_sha256`, `object_triangles`, `last_build`, `build_history[-12:]`.

## Verify
- Verify izlenen hiçbir dosyayı değiştirmez. Raporu stdout'a ve `%TEMP%/verify_<asset>_report.json`'a yazar.
- Kontroller: üçgen bütçesi, boyut/boy, tümü üçgen, alanı > 1e-10 (sıfır alanlı üçgen yok), modifier yok, ölçek 1, pivotlar meta ile 0.2 mm içinde, FBX DiffuseColor = hex'in lineer karşılığı, FBX üçgenleri = stats, son iki build'de aynı hash, parça çakışması (araç 1–2 cm, karakter 2–3 cm), render PNG'leri var ve koyu değil.
- Kabul komutunda yalnızca verify koşar, build koşmaz.

## Render
- Standart set: ön, yan, arka, üç çeyrek; varyant lineup; konseptle yan yana `compare_<asset>.png`; araçta `scale_with_minivan`, karakterde 1.50 m boy çizgisi.
- Kadrajı tahminle ayarlama: önemli noktaları `bpy_extras.object_utils.world_to_camera_view` ile izdüşür ve ölç.
- Koyu kare: OIDN hatası exit 0 ile kara kare yazabilir. Köşe pikselleri eşiğin altındaysa en fazla 3 kez yeniden render et (denoise kapalı).
- Hero subdivision yalnızca render sırasında eklenir, `finally` ile kaldırılır, FBX'e girmez.
- Log ve OptiX önbelleği commit'e girmez (`.gitignore`).

## Ortak modül
Yeni betikler kopyala-yapıştır yerine `tools/blender/rt_common.py` modülünü import eder (varsa). Mevcut betikleri modüle taşıma; hash'leri değişir.
