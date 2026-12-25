# ADR-0004: Oturum güvenliğini sertleştirme

Durum: Kabul edildi ve uygulandı

## Bağlam

Şu anki oturum modeli basit: girişte 60 dakikalık bir JWT dönüyor ve web istemcisi onu `localStorage`'da tutuyor. Sonradan
giriş uçlarına rate limit kondu, denemeler maskeli olarak log'lanıyor ve token'dan kişisel veri çıkarıldı.
Ama iki zayıf nokta duruyor:

1. `localStorage` XSS'e açık. Sayfaya bir şekilde script enjekte edilirse token okunup başka bir yere gönderilebilir. Angular'ın
   şablon kaçışları ve sıkı CSP bu riski düşürüyor ama sıfırlamıyor.
2. Token geri alınamıyor. Çalınan bir token, süresi dolana kadar (60 dakika) geçerli. Çıkış yapmak sadece tarayıcıdaki kopyayı siliyor.

## Karar

Bankacılık uygulamalarında yaygın olan iki token'lı modele geçilecek:

| | Erişim token'ı | Yenileme token'ı |
|---|---|---|
| Ömür | 5–10 dakika | 8 saat (kayan), oturum başına en çok 12 saat |
| Nerede | Sadece bellekte (Angular servisinde bir signal) | `HttpOnly; Secure; SameSite=Strict` cookie, path `/api/auth/refresh` |
| Script okuyabilir mi | Evet, ama sekme kapanınca yok olur | Hayır |
| Sunucuda | Saklanmaz | Hash'i `dbo.RefreshTokens` tablosunda: kullanıcı, oluşturulma, son kullanma, iptal zamanı, yerine geçen token |

Akış:
- Her yenilemede eski yenileme token'ı iptal edilip yenisi verilir (rotation).
- Daha önce kullanılmış bir yenileme token'ı tekrar gelirse bu çalınma belirtisidir ve o kullanıcının bütün oturumları iptal edilir
  (reuse detection).
- Çıkış, sunucudaki yenileme token'ını iptal eder. Böylece çalınmış bir kopya da işe yaramaz.
- Frontend'deki 401 yönetimi, login'e göndermeden önce bir kez `/refresh` dener.
- Cookie kullanıldığı için `/refresh` ve `/logout` uçlarına CSRF koruması gerekir: `SameSite=Strict` ve ek olarak özel bir başlık
  kontrolü.

## Neden iki aşamada

Bu değişiklik hem backend'de (yeni tablo, uçlar, rotation ve reuse kuralları) hem frontend'de (bellekte token, sessiz yenileme,
eşzamanlı isteklerin tek bir yenilemeyi beklemesi) oturumun tamamına dokunuyor. Yarım uygulanmış bir oturum mekanizması, olmamasından
daha tehlikeli: örneğin rotation var ama reuse detection yoksa, çalınan token sonsuza kadar yenilenebilir. Doğru yapılıp uçtan uca test
edilene kadar mevcut model korunuyor. Mevcut modelin riskleri `SessionService` belgesinde açıkça yazılı.

## Uygulama durumu

Sunucu tarafı tamam. Giriş ve kayıt yenileme token'ını `HttpOnly; Secure; SameSite=Strict; Path=/api/auth`
cookie'sinde veriyor, `POST /api/auth/refresh` rotation ile yeni çift veriyor, `POST /api/auth/logout` token'ı iptal ediyor.
Kullanılmış bir token tekrar gelirse kullanıcının bütün oturumları kapanıyor, bu bir entegrasyon testiyle kilitli ve kod bilerek
bozulduğunda test kırılıyor. Token veritabanında yalnızca SHA-256 özeti olarak duruyor. Cookie'yi kullanan iki uç `X-Requested-By`
başlığını da istiyor (CSRF).

Web istemcisi de geçti. Erişim token'ı yalnızca bellekte duruyor, sayfa yenilenince uygulama açılmadan cookie ile yenisi alınıyor. 401 alan istek tek bir yenilemeden sonra tekrar deneniyor. Birlikte düşen istekler aynı yenilemeyi bekliyor. Sekmeler de Web Locks ile sıraya giriyor, çünkü aynı anda gelen iki yenileme tek kullanımlık cookie için hırsızlık gibi görünürdü. `Jwt:ExpiresMinutes` 10 oldu.

Kayan süreye sonradan bir tavan eklendi. Her yenileme yeni token'a tam 8 saat veriyordu, yani en az 8 saatte bir kullanılan bir
oturum hiç bitmiyordu; çalınmış bir cookie düzenli yenilenerek sonsuza kadar açık tutulabilirdi. Artık her token oturumun
başladığı anı (`SessionStartedAt`) taşıyor, bu an yenilemede yeni token'a aynen geçiyor ve hiçbir token bu andan 12 saat sonrasını
geçemiyor (`Session:MaxSessionHours`, ASVS 3.3.2). Sonra müşteri şifresini yeniden giriyor.

## Sonuçlar

- Çalınan bir erişim token'ı en fazla 10 dakika işe yarar, çıkış yapmak yenileme token'ını sunucuda iptal eder.
- Çalınan bir yenileme token'ı, ne kadar yenilenirse yenilensin, oturum açıldıktan en fazla 12 saat sonra işe yaramaz.
- "Kullanılmış token tekrar gelince bütün oturumlar kapanır" senaryosu bir entegrasyon testiyle kilitli.
