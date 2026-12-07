# HEGOMONYA Veri Modeli Standardi (v1)

Bu belge oyundaki veri alanlarini standartlar. Sehir/ulke adlari (name) Turkce karakterlerle korunur.

## Genel Kurallar
- JSON anahtar dili: `snake_case`
- C# runtime property dili: `PascalCase`
- Kimlik/tag alanlari BUYUK harf (`TR`, `SA`, `GB`)
- Isim alanlari UTF-8 Turkce karakter destekli tutulur

## Country (countries.json)
- `tag` (string, zorunlu): ulke tagi
- `name` (string, zorunlu): ekranda gosterilecek ulke adi (Turkce)
- `display_name_ascii` (string, opsiyonel): sadece fallback/yedek
- `primary_color` (string, zorunlu): `#RRGGBB`
- `secondary_color` (string, opsiyonel)
- `treasury` (number, opsiyonel)
- `manpower` (number, opsiyonel)
- `province_ids` (string[], opsiyonel): MapV2 içindeki ülkeye ait vilayet kimlikleri
- `province_count` (number, opsiyonel): `province_ids` uzunluğunun hızlı doğrulama sayacı

## Province (provinces.json)
- `id` (string, zorunlu): benzersiz vilayet id
- `name` (string, zorunlu): ekranda gosterilecek vilayet adi (Turkce)
- `display_name_ascii` (string, opsiyonel): sadece fallback/yedek
- `type` (string, zorunlu): `land|lake|sea|ocean` (`lake`, kara hareketi ve sahipliği olmayan iç su province'idir)
- `owner_tag` (string, opsiyonel): sahip ulke tagi
- `color` (string, zorunlu): `#RRGGBB` id-map rengi
- `cx`,`cy`,`min_x`,`min_y`,`max_x`,`max_y` (number, zorunlu)
- `ekonomi`,`nufus`,`sadakat` (number, zorunlu)
- `country_name` (string, opsiyonel): BoundaryMap eşlemesinden türetilen ülke adı
- `country_assignment_confidence` (number, opsiyonel): sınır bölgesi örtüşme oranı (0..1)
- `country_assignment_pixels` (number, opsiyonel): eşlemede kullanılan BoundaryMap piksel sayısı

## Runtime Esleme (C#)
- `ProvinceData.OwnerTag` <-> JSON `owner_tag`
- `ProvinceData.DisplayName` once `name`, sonra `display_name_ascii`, sonra `id`
- `CountryData.DisplayName` once `name`, sonra `display_name_ascii`, sonra `tag`

## Uyumluluk Notu
- Eski kodda `ownerTag`/`owner_tag` birlikte gecse de tek dogru kullanim `OwnerTag` property uzerinden olmalidir.
