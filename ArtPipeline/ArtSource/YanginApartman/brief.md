# Brief: Yangın apartmanı mekânı

**Durum:** taslak, kullanıcı onayı bekliyor. Üretim başlamadı. (2026-12-24, claude)

AMAÇ: Yangın bölümünün mekânını üretmek: 4 katlı apartman, 3 oynanabilir kat, önünde sokak. İki aşama var. Aşama 2, kullanıcı Aşama 1'de ölçü seçmeden başlamaz.

ÖNCE OKU: `tools/blender/KURALLAR.md`. Örnek betik: `build_bolum1_ucurum.py`. `rt_common.py` kullanılır.
Plan: `ArtSource/YanginApartman/kat_plani.svg`. Ölçü denetimi: `plan_check.py` (`PLAN OK`).

## Kullanıcı kararları
- Dış görünüş `references/01_dis_cephe.jpg` (Akdeniz mahallesi), iç düzen `references/02_ic_plan.jpg`. Kesitteki düz çatılı bej cephe kullanılmaz.
- Dışarıdan 4 kat, oynanabilir 3 kat (zemin, 1, 2). 6–8 sakin, 8–10 dakika.
- Yangın oda oda söner, yan odadan yeniden alevlenebilir. Söndürme tüple yapılır.
- Branda sokakta sabit durur ve tek balkona hizmet eder. Hortum ve hidrant dekordur.
- Asansör yok. Koridor en az 1,9 m.
- Yazı, logo, kültüre özgü öğe yok. 01'deki tabela çizgileri alınmaz.

## Koordinat
X cephe boyunca (bina ortası 0), −Y sokak, +Y arka, ön cephe Y = 0, zemin kat döşemesi ve kaldırım Z = 0.

## Ölçüler
Ölçü kaynağı bu tablodur, görsel değil. Aşama 1 iki ölçüyü de üretir.

| Öğe | A (varsayılan) | B (ferah) |
|---|---|---|
| Kat adımı / tavan altı (döşeme 0,25) | 2,80 / 2,55 | 3,20 / 2,95 |
| Bina, X × Y | 13,0 × 11,2 | 13,0 × 12,1 |
| Koridor genişliği | 1,9 | 2,4 |
| Salon (ön) | 4,5 × 4,5 | aynı |
| Yatak odası (arka) | 4,5 × 4,0 | 4,5 × 4,4 |
| Merdiven boşluğu, X | 3,2 | 3,2 |
| Merdiven kolu: genişlik, eğim, yatay boy | 1,4; 30°; 2,425 | 1,5; 30°; 2,771 |
| Kol başına basamak | 8 × 0,175 | 9 × 0,178 |
| Ara sahanlık derinliği | 1,725 | 1,779 |
| Yangın merdiveni: kol, eğim, yatay boy | 0,9; 32°; 2,24 | 0,9; 32°; 2,56 |
| Saçak / mahya yüksekliği (çatı 20°) | 11,2 / 13,24 | 12,8 / 15,0 |

İki ölçüde ortak: dış duvar 0,25 · iç duvar 0,15 · oda kapısı 1,1 × 2,05 · bina girişi 1,6 × 2,1 · yangın çıkışı 1,0 × 2,05 · balkon 2,4 × 1,2, korkuluk 0,8, merkez X = ±4,0 · yangın merdiveni sahanlıkları 1,3 (kapı önü) ve 1,0 (ara), duvardan çıkıntı 1,9 · branda çapı 3,0, merkez (−4,0; −2,9), kenar yüksekliği 0,8 · kaldırım 5,0, yol 7,0, bordür 0,12.

## Kat düzeni
- **Her üst kat:** ortada önde kat holü (sokağa pencereli, koridora açık), arkada U merdiven. Koridor bina boyunca uzanır, +X ucunda yangın çıkışı var. Solda A, sağda B dairesi: önde salon, arkada yatak odası. Her odanın koridora kapısı X = ±3,0'da. Salondan balkona kapı var.
- **Zemin kat:** giriş holü, koridorun sağ yarısı, B dairesi. Sol taraf (dükkân, depo) kapalı kabuktur. Dükkânın çizgili tentesi 1. kat balkonunun altında kalır.
- **2. kat:** merdiven burada biter, çıkış kolunun yerinde korkuluk var.
- **3. kat:** yalnız dış kabuk; iç oda ve collider yok. Yangın merdiveni buraya dekor olarak devam eder.
- Yan cephenin yangın merdivenine bakan kısmında yatak odası penceresi olmaz; pencere arka duvardadır.

## İşaretler (`markers.json`)
- `FireNode`: 21 adet. Üst katlarda 8 (4 oda, kat holü, koridor sol, koridor sağ, merdiven), zeminde 5 (giriş holü, koridor, merdiven, B salon, B yatak). Her düğüme kapı/açıklık komşulukları yazılır.
- `FireStart`: 2. kat B salon. 3. kat pencerelerinde yalnız görsel alev noktaları.
- `Resident_01…07`: zemin B yatak · 1. kat A balkon (branda), A yatak, B salon · 2. kat A balkon, A yatak, B yatak.
- `Trampoline`, `Hydrant`, `PlayerSpawn`, `DeliveryArea` (X 6…12, Y −11…−6), `Minivan`, `Ambulance`. Araçlar, tüpler, mobilya ve karakterler FBX'e girmez.
- Merdiven ve yangın merdiveninin collider'ı düz eğik kutudur, basamak collider'ı yoktur. Duvarlar kutu collider listesi olarak yazılır.

## Oyun alanı sınırı
X −13…+14, Y −12…bina arkası + 2,0. Solda bitişik 2 katlı ev, karşıda ve sağda alçak evler, arkada bahçe duvarı görüşü kapatır. Sınırın dışı yalnız arka plandır.

## Aşama 1: gri kutu
- Tek parametrik betik A ve B'yi üretir. Renk düz gri, kapı ve merdiven ayrı renk. Süs yok. Ölçü başına ≤8k üçgen.
- Render: üstten kat kesitleri, sokak görünümü, koridorda ve merdivende oyuncu kamerası (pivot 1,3 m, mesafe 3,0 m). Karelerde 1,50 m ve 1,0 m (eğik) manken ile 2,1 m sedye bulunur.
- Unity'de ölçülecekler: koridorda ve merdivende kamera mesafesi, sırtta kişi taşıma ve bırakma, eğilerek geçiş, yangın merdiveninden iniş.
- **Bitti:** `kabul.sh` OK, kullanıcı oynayıp A veya B'yi (ya da ara değeri) seçti.

## Aşama 2: görünüş
- Cephe: turuncu ve krem sıva, kiremit beşik çatı, bacalar, yeşil panjur, saksılar, çamaşır ipi, çizgili tenteli dükkân. Kaldırım ve yol arnavut kaldırımı; taşlar tek tek modellenmez, büyük düzensiz lekelerle anlatılır.
- Işık: gün batımı. Başlangıç renkleri (01'den örneklendi, ışık etkisi içerir, ilk render'da ayarlanır): turuncu `#BB663A`, krem `#D6B389`, kiremit `#A25B3D`, tente `#D46748`, taş `#AD8E70`. Panjur ve demir rengi örneklenemedi, görselden göz kararı seçilir.
- İsli duvar ve yanık kapı ayrı malzeme varyantıdır, geometri değişmez.
- Üçgen: oynanabilir alan ≤60k. Dağılım: üç iç kat 27k, 3. kat ve çatı 5k, cephe ve balkonlar 10k, iki merdiven 8k, sokak 8k (toplam 58k). Arka plan ≤30k.
- Modüller ayrı FBX: kat başına `Shell_F0…F3`, `Roof`, `Facade`, `Stairs`, `FireEscape`, `Street`, `Backdrop`, `Door` (menteşe pivotlu). Kat modüllerinin ayrı olması kesit görünüm ve kamera için gerekir.
- **Bitti:** `kabul.sh` OK, kullanıcı sokak ve koridor kadrajını onayladı, `markers.json` güncel.

ÇIKTI: `Export/YanginApartman/` → `SM_YanginApartman_<Modül>.fbx` (Aşama 1'de `SM_YanginApartman_Greybox_A.fbx`, `_B.fbx`), `yangin_apartman_meta.json`, `markers.json`, `stats.json`, `renders/round_NN/`
SAHİP: `tools/blender/build_yangin_apartman.py`, `verify_yangin_apartman.py`, `Export/YanginApartman/**`. DOKUNMA: diğer her şey.
KABUL (Aşama 1): `bash tools/blender/kabul.sh yangin_apartman Export/YanginApartman/SM_YanginApartman_Greybox_A.fbx Export/YanginApartman/SM_YanginApartman_Greybox_B.fbx`

## Brief yazarının varsayımları (kullanıcı değiştirebilir)
1. Branda 1. kat A balkonuna hizmet eder (düşüş 2,8 m). 2. kat sakini içeriden indirilir.
2. Sakin sayısı 7. Yangın 2. kat B salonda başlar.
3. Sedye iç mekâna girmez, içeride sırtta taşınır. Merdivende sedye dönüşü ölçülmedi.
4. 1,9 m koridorda kamera davranışı ölçülmedi. A ve B bu yüzden birlikte denenir.
