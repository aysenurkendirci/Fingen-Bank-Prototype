# ADR-0021: Başka bankalardan gelen para ve banka kartı verilmesi

Durum: Kabul edildi

## Bağlam

Hesaplar boş açılıyordu ve sisteme dışarıdan para girmenin bir yolu yoktu: bakiyeler yalnızca müşteriler arasında
dolaşabiliyordu, onlar da sıfırdan başlıyordu. Kart da aynı durumdaydı. Ayarlanabiliyor, kapatılabiliyor, kartla ödeme
yapılabiliyordu ama hiçbir akış kart vermiyordu; kartları yalnızca testler veritabanına yazıyordu. Gerçek bir müşteri
arayüzden ne transfer, ne otomatik birikim, ne de kart ödemesi deneyebiliyordu.

Gerçek bir bankada müşterinin maaşı başka bir bankadan FAST ya da EFT ile gelir. Takas sistemi parayı alıcının bankasına
bildirir, banka müşterisini alacaklandırır, bankalar arasındaki hesap daha sonra TCMB üzerinden kapanır. Banka kartı da
vadesiz hesaba bağlı olarak verilir.

## Karar

Gelen para
- Takas sistemi `POST /api/payment-network/incoming` ile bildirir. Kart işlemcisi gibi müşteri oturumuyla değil,
  bankayla paylaştığı anahtarla gelir (`X-Payment-Network-Key`, `PaymentNetwork:ApiKey`). Anahtar ayarlı değilse uç
  hiç yoktur (404). İki ağın anahtar kontrolü tek bir sınıftadır (`NetworkKeyAttribute`).
- Para bankanın FAST takas hesabından (`TR53 9999 9000 0000 0000 0000 02`) müşteriye geçer: iki taraflı kayıt, hesap
  kilitleri ve ekstre her transferdeki gibidir. Takas hesabı, kart takas hesabı gibi kimsenin giriş yapamadığı bir
  banka kullanıcısına aittir, IBAN ile ona para gönderilemez.
- Takas hesabının bakiyesi bankanın takas sistemindeki pozisyonudur ve para geldikçe sıfırın altına iner: takas
  sisteminin bankaya borcu. Negatif bakiye istisnası yalnızca bu hesaptadır. Veritabanı kuralı hem bakiyede hem de
  defter kaydının `BalanceAfter` alanında bu hesabı adıyla anar; müşteri hesapları ve kart takas hesabı için kural
  değişmedi.
- Alıcının adı hesap sahibininkiyle eşleşmeli, hesap açık olmalı ve para TL olmalıdır. Sıra gönderenin düzeltebileceği
  sıradır ve ad önce bakılır, böylece hesap hakkında başka bir şey söylenmez. Uymayan ödeme reddedilir: 200 ve bir sebep
  koduyla döner (`UnknownAccount`, `NameMismatch`, `AccountNotUsable`, `CurrencyNotSupported`), para takas sisteminde
  gönderene geri döner.
- Takas sistemi cevabı alamayıp tekrar gönderirse aynı referans aynı cevabı alır ve para bir kez yatar. Aynı referansla
  farklı bir ödeme 422 alır. Anahtar, takas kullanıcısının transfer anahtarıdır (`fast#` ve referans), dolayısıyla
  müşterilerin anahtarlarıyla çakışmaz.
- Müşteri bildirim merkezinden haber alır, ekstrede gönderenin adı ve açıklama görünür. Gelen para, müşteriler
  arasındaki transfer gibi otomatik birikim kurallarını tetikler: maaş gelince payı aynı işlemde hedefe geçer.
- Gelen ödemeler `payments.Transfers` içinde ayrı bir türdür (`Kind = 'Incoming'`). Olay kuyruğuna yazılmaz: dolandırıcılık
  taraması müşterinin kendi çıkışlarına bakar (ADR-0020).

Banka kartı
- Müşteri `POST /api/cards` ile vadesiz TL hesaplarından birine banka kartı alır. Hesap başına iptal edilmemiş tek kart
  olabilir; yabancı para hesabına ve hedeflerin kumbara hesaplarına kart verilmez.
- Kurallar hesap satırı kilitliyken bakılır, aynı anda gelen iki istek aynı hesaba iki kart veremez.
- Kart açık, temassız ve internet kullanımı açık başlar. Limitler `Banking` ayarından gelir (günlük 20.000, aylık
  100.000 TL), müşteri hemen değiştirebilir. Kart numarasının yalnızca son dört hanesi tutulur (PCI DSS); gerçek
  numarayı kart şemasının kasası verirdi, bu prototipte son dört hane rastgele seçilir.
- Hesap kapanınca üstündeki kart iptal edilir; o andan sonra her ödemesi zaten reddedilirdi.

## Sonuçlar

- Reddedilen gelen ödemeler kaydedilmez. Hiçbir şey değişmediği için tekrar sorulduğunda aynı hesap aynı cevabı verir;
  hesap arada açılırsa cevap da değişir. Gerçek bir bankada iade kaydı tutulur; bu, referansla anılan yeni bir tablo
  olarak eklenebilir.
- Bankadan dışarı para gönderme (giden FAST, EFT) modellenmedi; transferler banka içinde kalır.
- Takas hesabının TCMB ile kapanışı modellenmedi; bakiyesi negatif kalır ve büyür. Gerçek bir bankada gün sonunda
  mutabakatla sıfırlanır.
- Bütün gelen ödemeler aynı takas hesabı satırını kilitler, kart ödemelerindeki gibi sırayla yazılır (ADR-0018).
- Paylaşılan bir anahtar, takas sistemi bağlantısı için en zayıf seçenektir. Gerçek bağlantıda karşılıklı TLS ve
  ağın adres listesi de olur.
