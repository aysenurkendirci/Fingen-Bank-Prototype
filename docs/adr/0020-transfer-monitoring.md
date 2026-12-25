# ADR-0020: Tamamlanan transferlerin dolandırıcılık açısından taranması

Durum: Kabul edildi

## Bağlam

Her transfer ve kart ödemesi outbox üzerinden `payments.transfer-completed` olayı olarak yayınlanıyordu (ADR-0009), ama onu
dinleyen yoktu. Oysa en sık görülen dolandırıcılık türleri bir transferin kendisinden değil, müşterinin alışkanlığından
sapmasından anlaşılır: ele geçirilmiş bir oturumdan peş peşe yapılan ödemeler, ilk kez para gönderilen birine büyük bir tutar,
hesabın bir anda boşaltılması.

Bu kontrolü transferin içine koymak cazip ama yanlış olurdu. Transfer, müşterinin beklediği ve kilitleri tuttuğu bir işlem;
yavaşlayan ya da hata veren bir kural ödemeyi de durdururdu. Ödemeyi engelleyen bir kural ayrıca itiraz yolu, inceleme kuyruğu ve
çağrı merkezi gerektirir.

## Karar

- Tarama, olayı broker'dan alan ayrı bir tüketicidir (`TransferMonitorConsumer`). API ile aynı süreçte çalışır, ama transferle
  tek bağı yayınlanan olaydır. Başka bir servise taşınması yayıncıda değişiklik istemez.
- Kendi kalıcı kuyruğu (`fraud-monitoring`) vardır; tüketici kapalıyken gelen olaylar orada bekler. Mesaj, tarama commit
  edildikten sonra onaylanır. Hata veren mesaj bir kez daha denenir, ikinci hatada ya da hiç okunamıyorsa dead-letter kuyruğuna
  gider ve arkasındakileri bekletmez. Broker giderse tüketici kendisi yeniden bağlanır.
- Teslim en az bir kez olduğu için işlenen her `MessageId` `monitoring.HandledMessages` tablosuna yazılır. Aynı mesaj ikinci kez
  gelirse atlanır; aynı transfer için ikinci bir uyarı da açılmaz. İşaretleme ve uyarı aynı transaction'dadır.
- Kurallar Domain'dedir (`TransferScreening`) ve bilerek sadedir:
  - Son 10 dakikada başkalarına 5 ya da daha fazla ödeme. Kart ödemeleri de sayılır; çalınan kart böyle denenir.
  - Daha önce hiç para gönderilmemiş bir hesaba 10.000 TL ve üstü.
  - En az 5.000 TL gönderip hesapta öncekinin onda birinden azını bırakmak.
  Tutar kuralları lira transferlere uygulanır. Müşterinin kendi hesapları arasındaki aktarımlar hiçbir kurala girmez.
- Tarama ödemeyi durdurmaz; para zaten gitmiştir. Bulgu `monitoring.Alerts`'e dolandırıcılık ekibi için yazılır ve müşteriye
  bildirim merkezinden haber verilir, çünkü işlemi kendisinin yapıp yapmadığını en hızlı o bilir.
- Müşteri "Güvenlik uyarıları" ekranında her uyarıyı yanıtlar:
  - "Bu işlem bana ait" uyarıyı kapatır ve şifre ister. Oturumu çalan biri kendi ödemesini böyle onaylayıp izini
    silemez. Yanlış şifre, giriş ekranındaki gibi sayılır ve kilide götürür.
  - "Bu işlemi ben yapmadım" hiçbir şey sormaz, çünkü yalnızca müşteriyi korur. Bütün aktif kartları geçici olarak kapatır,
    bu oturum dahil bütün oturumları sonlandırır ve müşteriye yeniden girip şifresini değiştirmesini söyler.
  - Yanıt bir kez verilir ve `monitoring.AlertAnswers`'a ayrı bir satır olarak eklenir; uyarının kendisi değişmez. Yanıt,
    kartlar ve oturumlar tek transaction'dadır. Şifre bundan önce, ayrı denetlenir; aksi halde geri alınan transaction yanlış
    şifre sayacını da geri alırdı.
- Uygulamada personel rolü yok, bu yüzden ekran müşterinin ekranıdır. Ekibin göreceği yanıtlar uyarının yanında durur.
- Uyarılar 8 yıl saklanır (5549 sayılı Kanun, madde 8), işlenen mesaj kimlikleri bir hafta. Uyarının transfere yabancı anahtarı
  yoktur; transfer 10 yıl sonra arşive taşınabilir (ADR-0019), uyarı onu bekletmemeli.
- API'nin login'i uyarı ekleyip silebilir ama değiştiremez.

## Sonuçlar

- Bir tarama hatası ya da yavaşlığı transferi etkilemez. Broker kapalıyken olaylar outbox'ta, tüketici kapalıyken kuyrukta
  bekler.
- Kurallar transferin üzerinden saniyeler sonra çalışır. Ödeme anında karar vermek gerekseydi (örneğin kart ödemesinde) kural
  yetkilendirmenin içine girmeliydi; kartın kendi limitleri bunun yerini tutuyor (ADR-0018).
- Dolandırıcılık ekibinin kendi ekranı yok. "Ben yapmadım" yanıtını izleyen arama, itiraz ve para iadesi bu prototipin dışında.
- Uyarılar müşteriye gerekçeleriyle gösterildiği için KVKK veri indirme dosyasına da girer.
- Entegrasyon testleri taramayı komutla doğrudan çalıştırır ve broker istemez. Broker üzerinden uçtan uca test, RabbitMQ'nun
  olduğu CI'da çalışır.
