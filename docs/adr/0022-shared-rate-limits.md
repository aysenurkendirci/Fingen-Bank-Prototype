# ADR-0022: İstek sınırlarının sayaçları Redis'te

Durum: Kabul edildi

## Bağlam

Giriş, para hareketi, ağır istekler ve genel tavan için istek sınırları vardı, ama sayaçları her API sürecinin kendi
belleğindeydi. API birden fazla kopyayla çalışınca bir istemcinin hakkı kopya sayısı kadar artıyordu: dakikada 10
giriş denemesi, üç kopyada 30 oluyordu. Yük dengeleyici istekleri dağıttıkça bu, şifre denemeye karşı konan sınırı
sessizce gevşetiyordu.

## Karar

- `RateLimiting:Redis` ayarlıysa (StackExchange.Redis bağlantı metni) bütün sınırlar Redis'te sayılır ve bütün API
  kopyaları aynı bütçeyi görür. Ayar yoksa her süreç eskisi gibi kendi belleğinde sayar; tek kopyalık bir kurulum Redis
  olmadan çalışır.
- Docker Compose ve CI, Redis yerine Valkey kullanır. Redis'in açık kaynak lisanslı devamıdır, aynı protokolü konuşur;
  uygulama ikisini ayırt etmez. Sayaçlar yeniden başlatmadan sonra değersizdir, diske yazılmaz.
- Sabit pencere aynı kalır. Tek bir Lua betiği sayacı artırır ve pencereyi başlatır, böylece arada bir çökme süresiz bir
  sayaç bırakamaz. Reddedilen istek, pencerenin bitmesine kalan süreyi `Retry-After` olarak alır.
- Redis'te istemcinin IP adresi ya da kullanıcı kimliği değil, SHA-256 özeti durur: depo istemcileri ayırt etmeli,
  kim olduklarını bilmemeli.
- Redis'e ulaşılamazsa istek, o süreçteki yedek sayaçla sayılır ve API cevap vermeye devam eder. Bu olay dakikada en
  çok bir kez günlüğe yazılır. Bağlantı kendiliğinden yeniden kurulur; zaman aşımı bir saniyedir, yavaş bir depo
  istekleri bekletmez.
- Bir isteğin cevabı Redis'e gidip gelmeyi gerektirir, bu yüzden limiter yalnızca asenkron cevap verir. ASP.NET'in
  sınırlama ara katmanı önce beklemeden sorar, sonra bekleyerek sorar; ilk soruya "henüz değil" denir.

## Sonuçlar

- Redis çökerse sınırlar kopya başına geçerli olur, yani geçici olarak gevşer. Çökme anında API'yi durdurmak yerine
  bu seçildi: bir banka uygulamasında sınırlama deposu yüzünden girişin kapanması daha büyük bir zarar.
- Her sınırlanan istek Redis'e bir gidiş dönüş ekler (yerel ağda bir milisaniyenin altında).
- Sabit pencere, pencere sınırında kısa bir patlamaya izin verir: bir pencerenin sonu ile sonrakinin başı birlikte
  iki pencerelik istek alabilir. Bu sınırların amacı için yeterli; kayan pencere aynı betikle yazılabilir.
- Redis'in kendisi ayrı bir servis olarak işletilmeli. Compose'ta şifreyle korunur ve dışarıya portu açık değildir.
