# ADR-0018: Kart ödemelerinin onaylanması

Durum: Kabul edildi

## Bağlam

Müşteri kartının temassız ve internet kullanımını, günlük ve aylık limitini ayarlayabiliyor, kartı geçici olarak
kapatabiliyordu. Ama hiçbir kart ödemesi bu ayarları okumuyordu: ayarlar kaydediliyor ve doğrulanıyor, sonra kimse
bakmıyordu. Gerçek bir bankada bu soruyu kart işlemcisi sorar: "Bu kartla bu işyerinde bu tutar geçsin mi?"

## Karar

- İşlemci `POST /api/card-network/authorisations` ile sorar. Müşteri oturumuyla değil, bankayla paylaştığı anahtarla
  (`X-Card-Network-Key`, `CardNetwork:ApiKey`) gelir; karşılaştırma sabit zamanlıdır. Anahtar ayarlı değilse uç hiç yoktur (404).
- Kart, bankanın işlemciye verdiği kimlikle anılır. Kart numarası bu sistemde tutulmaz (PCI DSS); işlemci numarayı kendi
  kasasında bu kimliğe çevirir.
- Karar domain'dedir (`CardAuthorisation.Decide`) ve sırası müşterinin düzeltebileceği sıradır: iptal ya da kapalı kart,
  kart türü, para birimi, internet ve temassız anahtarları, günlük ve aylık limit, hesabın durumu, bakiye. Kapalı bir kart,
  limit de dolmuş olsa "kart kapalı" der; önce açılması gerekir.
- Ret bir cevaptır, hata değil: 200 ve bir sebep koduyla döner, kaydedilir, müşteriye bildirilir. Reddedilen bir ödeme
  müşterinin kendisi de olabilir, kartı deneyen başkası da; iki durumda da bilmesi gerekir. İşlemciye bakiye söylenmez.
- Onaylanan ödeme aynı işlemde deftere yazılır: tutar müşterinin hesabından bankanın kart takas hesabına geçer. Defterin
  bütün kuralları (iki taraflı kayıt, negatif bakiye yok, hesap kilitleri) aynen geçerlidir. Takas hesabı, kimsenin
  giriş yapamadığı bir banka kullanıcısına aittir; IBAN ile ona para gönderilemez, ekstrede karşı taraf olarak görünmez.
- Kart ödemeleri `payments.Transfers` içinde ayrı bir türdür (`Kind = 'Card'`). İnternet bankacılığının günlük transfer
  limiti onları saymaz, kartın kendi limitleri vardır.
- Aynı karttaki ödemeler sırayla karara bağlanır: kart satırı işlem boyunca kilitlidir, aynı anda gelen iki ödeme günlük
  limitin altından birlikte kaçamaz. Gün ve ay İstanbul'a göre, veritabanı saatiyle hesaplanır.
- İşlemci cevabı alamayıp tekrar sorarsa aynı referansla aynı cevap döner ve para bir kez çekilir. Aynı referansla farklı
  bir istek 422 alır. Cevaplar, defter gibi, API'nin değiştiremediği kayıtlardır (ADR-0017).
- Müşteri her kartın son ödemelerini ve reddedilenlerin sebebini kart ekranında görür.

## Sonuçlar

- Yalnızca TL banka kartları modellenir. Kredi kartı için cevap `CardTypeNotSupported`, yabancı para için
  `CurrencyNotSupported`'dır; ikisi de kaydedilir.
- Para onay anında çekilir. Kart şemalarındaki provizyon ve sonradan gelen takas (ve aradaki iptal, iade, kısmi takas)
  modellenmedi; bunlar onay kaydına bağlı yeni kayıtlar olarak eklenebilir.
- Bütün kart ödemeleri aynı takas hesabı satırını kilitler, yani banka genelinde sırayla yazılır. Bu prototip için
  yeterli; gerçek bir bankada takas hesabına toplu kayıt atılır.
- Paylaşılan bir anahtar, işlemci bağlantısı için en zayıf seçenektir. Gerçek bir bağlantıda karşılıklı TLS ve
  işlemcinin adres listesi de olur.
