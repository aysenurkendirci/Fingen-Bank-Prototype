# Güvenlik

Bu bir portföy projesi, gerçek müşteri verisi tutmuyor. Yine de bir banka uygulamasından beklenen önlemlerle yazıldı. Bir açık bulursan herkese açık bir issue açmak yerine depo sahibine GitHub üzerinden özel olarak yaz ("Report a vulnerability").

## Tehdit modeli

STRIDE başlıklarına göre, neye karşı ne yapıldığı:

| Tehdit | Örnek | Önlem |
|---|---|---|
| Kimlik taklidi | Çalınan oturum, şifre deneme | Erişim token'ı 10 dakika ve yalnızca bellekte. Yenileme token'ı HttpOnly, Secure, SameSite=Strict cookie'de, her kullanımda yenilenir, tekrar kullanılırsa bütün oturumlar kapanır, oturum en çok 12 saat sürer. Giriş uçlarında IP başına istek sınırı. Art arda 5 yanlış şifre ya da kod hesabı 15 dakika kilitler; oturum içindeki şifre sorularında da sayılır, kilitlenince bütün oturumlar kapanır. İsteğe bağlı ikinci doğrulama: doğrulayıcı uygulama kodu, her kod bir kez. Her giriş müşteriye bildirilir. JWT'de algoritma HS256'ya sabit, anahtar en az 32 bayt ve kesintisiz döndürülebilir. |
| Kurcalama | Başkasının hesabından para çekmek, tutarı değiştirmek | Her hesap, hedef ve kart sorgusu kullanıcı kimliğiyle süzülür, başkasının kaydı 404 döner. Bakiye yalnızca defter kaydıyla değişir, veritabanı negatif bakiyeyi (bankanın FAST takas hesabı dışında) ve tek taraflı kaydı reddeder. API'nin veritabanı login'i defteri ve transferleri değiştiremez ya da silemez (ADR-0017). |
| İnkâr | "Bu transferi ben yapmadım" | Her para hareketi çift taraflı deftere ve outbox olayına yazılır, finans tabloları temporal tablolarla geçmişini saklar, her istek bir korelasyon kimliğiyle günlüğe düşer. Tamamlanan transferler olaydan taranır; peş peşe ödemeler, yeni birine büyük ilk ödeme ve hesabın boşaltılması uyarı olarak kaydedilir ve müşteriye bildirilir. Müşteri "ben yapmadım" derse kartları kapanır ve bütün oturumları sonlanır; "bana ait" demek şifre ister (ADR-0020). |
| Bilgi sızması | Kişisel verinin günlüğe, hata mesajına ya da başka siteye sızması | Günlüklerde T.C. kimlik numarası maskeli. Beklenmeyen hatalar ayrıntı vermeden 500 döner. Finansal yanıtlar önbelleğe alınmaz. Olaylarda kişisel veri yok. Bildirimlerde hesap numarasının yalnızca son dört hanesi geçer. KVKK için veri indirme ve silme var. İndirilen dosyada kullanıcının kendi girdikleriyle birlikte bankanın tuttuğu hesap hareketleri, kartlar, kart ödemeleri ve giriş güvenliği durumu da var; bildirimler de dahil. |
| Kart işlemcisi taklidi | Sahte bir işlemcinin karttan para çekmesi, aynı ödemenin iki kez çekilmesi, kartı deneyenin limitleri aşması | Onay ucu yalnızca işlemcinin anahtarıyla (sabit zamanlı karşılaştırma) açılır, anahtar ayarlı değilse uç yoktur; müşteri oturumu burada geçmez. Aynı referans aynı cevabı alır, para bir kez çekilir. Kart satırı karar boyunca kilitli, aynı anda gelen ödemeler limiti birlikte aşamaz. Her ödeme ve her ret müşteriye bildirilir; cevaplar API'nin değiştiremediği kayıtlardır (ADR-0018). |
| Takas sistemi taklidi | Sahte bir bildirimle hesaba para yatırmak, aynı ödemenin iki kez yatması | Gelen para ucu yalnızca takas sisteminin kendi anahtarıyla açılır, kart işlemcisinin anahtarı ve müşteri oturumu burada geçmez; anahtar ayarlı değilse uç yoktur. Aynı referans aynı cevabı alır, para bir kez yatar; aynı referansla farklı bir ödeme 422 alır. Alıcı adı hesap sahibininkiyle eşleşmeyen ödeme reddedilir. Para yalnızca bankanın FAST takas hesabından çıkar; eksiye inebilen tek hesap odur, veritabanı kuralı onu adıyla anar (ADR-0021). |
| Hizmet engelleme | Aynı anda yüzlerce transfer, dev istek gövdesi, ağır isteklerin peş peşe gönderilmesi | Para hareketlerinde kullanıcı başına dakikada 30 istek sınırı. Ekstre içe aktarma, demo geçmişi, hedef fotoğrafı ve veri dışa aktarma kullanıcı başına 5 dakikada 10 istekle sınırlı. Bütün uçlarda kullanıcı (oturum yoksa IP) başına dakikada 600 isteklik bir tavan var; sağlık kontrolleri bunun dışında. Sayaçlar bütün API süreçlerinin ortak deposunda tutulur, bir istemci süreç sayısı kadar fazla deneme yapamaz; depoda IP ve kullanıcı kimliği değil, özetleri durur. İstek gövdesi 1 MB ile sınırlı, dosya yükleme kendi sınırıyla. Dış kur kaynaklarına (VakıfBank, TCMB) zaman aşımı ve devre kesici; banka geç kalırsa TCMB'ye düşülür. |
| Yetki yükseltme | Başkasının hedefine para koymak, kumbaradan dışarı para göndermek, API üzerinden veritabanı sunucusunu ele geçirmek | Uç noktalar varsayılan olarak giriş ister. API veritabanına `sa` ile değil, yalnızca satır yetkisi olan kendi login'iyle bağlanır; şemayı yalnızca migrator değiştirir (ADR-0017). Kumbara hesabı yalnızca sahibinin hesaplarına para aktarabilir. Silinmiş kullanıcının token'ı geçerlilik süresi dolmadan da reddedilir. |

## Tarayıcı

- CSP yalnızca kendi betiklerine izin verir. Satır içi betik ve `eval` yasaktır, sayfa başka bir sitenin çerçevesine konamaz.
- Bu yüzden tema seçimini erkenden uygulayan betik ayrı bir dosyada durur ve kritik CSS satır içine alınmaz.
- `<style>` etiketleri yalnızca her istekte yeniden üretilen bir nonce ile kabul edilir. nginx aynı değeri hem sayfaya hem CSP başlığına yazar, Angular kendi stillerine ekler; dışarıdan sokulan bir `<style>` reddedilir. Bu yüzden sayfa kabuğu hiç önbelleğe alınmaz.
- Cookie kullanan uçlar `X-Requested-By` başlığını ister (CSRF). CORS yalnızca geliştirme ortamında `localhost:4200` için açıktır.
- Angular, şablonlardaki bütün değerleri kaçışlar. Kodda `innerHTML` ya da güvenliği atlayan bir çağrı yok.

## Veri

- Bütün SQL sorguları parametreli (Dapper), dinamik SQL yalnızca silme prosedüründe ve sabit metinle.
- Şifreler ASP.NET Identity'nin hash'iyle saklanır, en az 12 karakter, bir harf ve bir rakam istenir.
- Yeni bir şifre, bilinen veri sızıntılarında geçen şifrelerle karşılaştırılır (Pwned Passwords). Şifrenin SHA-1 özetinin yalnızca ilk beş karakteri dışarı gider ve yanıt dolgulu istenir; şifre, özetin tamamı ve müşteriye dair hiçbir bilgi sunucudan çıkmaz. Liste yanıt vermezse kayıt engellenmez, şifre kuralları yine geçerlidir.
- Her kaydın bir saklama süresi var: defter 10 yıl (TTK), sonra API'nin okuyamadığı arşive taşınır (ADR-0019); silinen müşterinin T.C. numarası 8 yıl (5549 sayılı Kanun), saklama yükümlülüğü olmayan veri hesap silinince hemen. Tablo ADR-0005'te.
- Dışarıdan gelen XML (TCMB kurları) DTD kapalı ve çözümleyicisiz okunur, boyutu sınırlıdır.
- VakıfBank API Portal'ın client id ve secret'ı yalnızca user-secrets'ta ya da ortam değişkeninde durur; repoya, CI'a ve günlüğe girmez. Secret yalnızca token isteğinin gövdesinde, HTTPS üzerinden gider.
- Hedef fotoğrafları uygulamada yeniden çizilerek küçültülür, böylece konum gibi EXIF bilgileri sunucuya hiç gitmez. Sunucu türü dosya adına değil ilk baytlarına bakarak belirler (yalnızca JPEG, PNG, WebP), en fazla 2 MB kabul eder ve fotoğrafı `nosniff` ve `default-src 'none'` ile döner.

## OWASP ASVS

ASVS 4.0'ın bu projeye dokunan maddeleri koda karşı denetlendi. "Kapatıldı" yazan satırlar, denetimde eksik bulunup sonradan düzeltilenler.

| Madde | Durum |
|---|---|
| 2.1.1 Şifre en az 12 karakter | Kapatıldı: 8 karakterdi, artık 12 ve bir harf ile bir rakam isteniyor. |
| 2.1.7 Sızmış şifre listesi kontrolü | Kapatıldı: kayıtta ve şifre değişiminde şifre Pwned Passwords listesine karşı denetlenir. |
| 2.2.1 Otomatik denemelere karşı koruma | Kapatıldı: IP başına istek sınırına ek olarak hesap başına kilit. 5 yanlış şifre ya da kod 15 dakika kilitler, kilit sırasında doğru şifre de kabul edilmez. |
| 2.2.3 Güvenlik olaylarının bildirilmesi | Her giriş, kilitlenme, şifre değişikliği, e-posta ya da telefon değişikliği ve ikinci doğrulamanın açılıp kapanması müşteriye bildirim olarak gider. İletişim bilgisi değişikliği önceden sessizdi. |
| 2.5.x / 3.x Oturum | Kısa ömürlü erişim token'ı, her kullanımda yenilenen HttpOnly cookie, tekrar kullanımda bütün oturumlar kapanır, çıkış sunucuda iptal eder, şifre değişince diğer oturumlar kapanır. 3.3.2 kapatıldı: yenilenen oturum şifre girildikten en çok 12 saat sonra biter; önceden düzenli kullanılan bir oturum hiç bitmiyordu. |
| 2.8.x Tek kullanımlık kodlar | RFC 6238 TOTP, RFC'nin test vektörleriyle doğrulanır. Anahtar AES-256-GCM ile şifreli saklanır, bir kod iki kez kullanılamaz, kapatmak için şifre ve geçerli bir kod gerekir. |
| 3.7.1 Hassas değişikliklerde yeniden doğrulama | Kapatıldı: ikinci doğrulamayı açmak yalnızca kod istiyordu; oturumu çalan biri kendi doğrulayıcısını bağlayıp müşteriyi dışarıda bırakabilirdi. Artık şifre de isteniyor. Şifre değiştirme, ikinci doğrulamayı kapatma ve hesap silme zaten şifre istiyordu. |
| Hesap tespiti (WSTG-IDNT-04) | Kapatıldı: kayıtlı olmayan bir T.C. numarası da bir şifre özeti kadar zaman alır; yanıt süresinden kimin müşteri olduğu anlaşılamaz. Şifre doğru olmadan ikinci doğrulamanın açık olup olmadığı söylenmez. Transfer ve harcama paylaşımında, var olmayan bir IBAN ile sahibine ait olmayan bir ad aynı cevabı alır ve hedef hesabın para birimi ancak ad doğruysa söylenir; önceden iki ayrı cevap, oturum açmış herkesin hangi IBAN'ların var olduğunu ve sahiplerinin adını denemesine izin veriyordu. |
| 4.1.x Erişim kontrolü | Her kayıt kullanıcı kimliğiyle süzülür; başkasının kaydı 404 döner, testlerle kilitli. |
| 5.x Girdi doğrulama ve XML | Bütün istekler sözleşme ve doğrulayıcılarla denetlenir, SQL parametreli, dış XML DTD kapalı okunur. |
| 7.1.x Günlükler | Kapatıldı: sızmış şifre kontrolünün adresi, şifre özetinin ilk beş karakteriyle günlüğe düşüyordu; artık düşmüyor. Kişisel veri maskeli, başarısız girişler kayıtlı, her istek bir korelasyon kimliği taşır. İsteklerin içeriği, şifreler, kodlar ve şifreden türetilen hiçbir değer günlüğe yazılmaz; beklenen 4xx yanıtlar hata olarak kaydedilmez. |
| 8.1.x Veri koruma | Finansal yanıtlar önbelleğe alınmaz, tarayıcıda token tutulmaz. |
| 13.1.x API | CORS yalnızca geliştirmede açık, istek gövdesi sınırlı. |
| 1.4.x / 14.1.x En az yetki | Kapatıldı: API Compose'da `sa` ile bağlanıyordu. Artık `fingen_app` rolündeki kendi login'iyle bağlanıyor; SQL Server ve RabbitMQ konsolu yalnızca makinenin kendisine açık. |
| 14.3.3 Sunucu bilgisi | Kapatıldı: API `Server: Kestrel` gönderiyordu, artık göndermiyor; nginx sürümünü gizler. |
| 14.4.x Güvenlik başlıkları | CSP (stiller için istek başına nonce), X-Frame-Options, nosniff, Referrer-Policy, Permissions-Policy, HSTS. |

## Otomatik kontroller

Her push'ta CI şunları yapar:
- Gizli anahtar taraması (gitleaks).
- Bilinen açığı olan NuGet paketlerinin ve tarayıcıya giden npm paketlerinin kontrolü.
- Katman kuralları.
- Bütün testler. Yetki ve güvenlik testleri de buna dahil: başkasının kaydına erişim, istek sınırları, CSRF başlığı, yabancı origin, zayıf ve sızmış şifre, hesap kilidi, çalınan oturumla şifre tahmini, iki adımlı doğrulama ve kodun tekrar kullanılması, JWT anahtar döndürme, şifreli anahtarın değiştirilmesi.
- Gerçek tarayıcıda uçtan uca testler.
- Bütün sistemin `docker compose` ile kurulup nginx üzerinden denenmesi; sayfadaki nonce'un CSP başlığındakiyle aynı olduğu ve her istekte değiştiği de burada denetlenir.

CodeQL, C# ve TypeScript kodunu güvenlik açıklarına karşı tarar. Dependabot da bağımlılık güncellemelerini her hafta önerir.

## Bilinen sınırlar

- Derleme ve test araçlarının kullandığı glob, minimatch ve picomatch için yayımlanmış uyarılar (ReDoS) var. Bunlar tarayıcıya gitmez, yalnızca projenin kendi dosya kalıplarını işler. picomatch'in düzeltilmiş bir sürümü henüz yok; glob ve minimatch düzeltmeleri, Angular'ın derleme araçlarının istemediği yeni ana sürümlerde. Angular araçları güncellendikçe kendiliğinden kalkacaklar.
- Uygulamanın kendisi HTTPS sunmaz, TLS önündeki ters vekilde biter. HSTS başlığı bu durumda anlam kazanır.
- İkinci doğrulama isteğe bağlıdır ve yalnızca doğrulayıcı uygulama kodu olarak vardır. BDDK internet bankacılığında her girişte ikinci doğrulama bekler; zorunlu kılmak bir ayar, SMS kodu ise bir SMS sağlayıcısı gerektirir.
- Kayıt, T.C. numarası zaten kayıtlıysa bunu söyler; girişteki süre eşitlemesi bu yüzden tek başına kayıtlı numaraları gizlemez. Kayıt IP başına dakikada 10 istekle sınırlı. Gerçek bir bankada kayıt, numaranın sahibine giden bir kodla (SMS, e-Devlet) doğrulanır ve cevap herkese aynı olur; bu prototipte o kanal yok.
- Hesap kilidi, bir T.C. numarasının kayıtlı olduğunu beş denemeden sonra belli eder. Kilit olmasaydı şifre birçok adresten sınırsızca denenebilirdi; bankaların da kabul ettiği bir takas.
- İkinci doğrulama anahtarlarını şifreleyen anahtar (`Security:EncryptionKey`) `Security:PreviousEncryptionKeys` ile kimse yeniden kurulum yapmadan döndürülebilir, ama anahtar kaybolursa müşterilerin doğrulayıcıyı yeniden kurması gerekir. Anahtar yedeklenmelidir.
- İstek sınırlarının sayaçları `RateLimiting:Redis` ayarlıysa bütün API süreçlerinin ortak deposunda (Redis ya da Valkey) tutulur. Depoya ulaşılamazsa her süreç geçici olarak kendi sayacına döner: sınır o süre boyunca süreç sayısı kadar gevşer ama API cevap vermeye devam eder (ADR-0022).
- Kart işlemcisi kendini paylaşılan bir anahtarla tanıtır. Gerçek bir bağlantıda buna karşılıklı TLS ve işlemcinin adres listesi eklenir.
- JWT tek bir paylaşılan HMAC anahtarıyla imzalanır. Anahtar `Jwt:PreviousKeys` ile kimsenin oturumu düşmeden değiştirilebilir, ama token'ları başka servisler de doğrulayacaksa asimetrik anahtara geçilmelidir.
- Stil öznitelikleri (`style="..."`) `style-src-attr` ile açık, çünkü ECharts araç ipuçlarını onlarla yazar. Bir öznitelik bir şey yükleyemez ya da çalıştıramaz. `style-src-attr` desteklemeyen eski tarayıcılarda bu ipuçları biçimsiz görünür.
