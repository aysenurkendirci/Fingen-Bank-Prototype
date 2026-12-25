# ADR-0019: Saklama süresi dolan defterin arşive taşınması

Durum: Kabul edildi

## Bağlam

Ticari defter ve belgeler, yapıldıkları yılın sonundan itibaren 10 yıl saklanır (TTK madde 82). ADR-0005 bu süreyi tabloya yazmış,
sonrasını "arşivleme işi" diye açık bırakmıştı. Bu yüzden defter, transferler, kart ödemeleri ve ekstre satırları hiç azalmadan
büyüyordu. Müşterinin ekstresi ve günlük limit sorguları da yükümlülüğü çoktan bitmiş kayıtların üzerinde çalışıyordu.

Süre dolunca kayıtları silmek de doğru değil. Bir anlaşmazlık, bir mahkeme ya da bir denetim yıllar sonra o hareketi
sorabilir; bunun için kaydın bankada bir yerde bulunması gerekir. Gerekmeyen şey, kaydın her gün kullanılan tablolarda ve
API'nin erişebildiği yerde durması.

## Karar

- Süresi dolan kayıtlar `archive` şemasına taşınır: transferler, defter satırları, kart ödemelerinin cevapları, ekstre satırları.
  Bir transfere bağlı olanlar onunla birlikte gider. Otomatik birikim çalışmaları arşive taşınır. Uygulamada ödenmiş bir
  harcama payı "ödendi" olarak kalır, yalnızca transfer bağlantısı arşive yazılır.
- Sınır, İstanbul saatiyle 10 yıl önceki yılın başıdır. 2016'da yapılan bir kayıt 2026'nın sonuna kadar saklanır ve
  2027'de arşive gider. Saat dilimi o günün ofsetiyle hesaplanır: Türkiye 2016 sonbaharına kadar kışın UTC+2'deydi.
- Taşıma `payments.ArchiveLedger` prosedüründe yapılır. Her çağrı en fazla bir parti kaydı tek ve kısa bir transaction'da
  taşır: `DELETE ... OUTPUT ... INTO archive.*`. Satır ya canlı tablodadır ya arşivdedir, ikisinde birden ya da hiçbirinde olmaz.
- API'nin login'i defterden satır silemez ve arşivi okuyamaz (ADR-0017). Prosedür bu yüzden sahibinin yetkisiyle çalışır,
  role yalnızca çağırma izni verilir. Arşiv şemasında rolün hiçbir yetkisi yoktur, ayrıca açıkça reddedilir.
- İş, saatlik bakım işinin (`Housekeeping`) bir adımıdır. Sınır yılda bir kez değiştiği için bir yılın arşivi bittikten sonra
  aynı yıl içinde tablo tekrar taranmaz. İki API süreci aynı anda çalışırsa `READPAST` her birine diğerinin kilitlemediği
  satırları verir.

## Sonuçlar

- Her defter satırı kendisinden sonraki bakiyeyi taşıdığı için en eski satırların gitmesi kalanları ve hesap bakiyesini
  değiştirmez. Devir kaydı gerekmez.
- Müşterinin ekstresi saklama süresinin başladığı yerden başlar. Daha eski bir hareket için talep uyum ekibine gelir ve arşivden
  karşılanır. Uygulama içindeki KVKK veri indirme dosyası da canlı kayıtları kapsar.
- Arşiv tablolarında yabancı anahtar ve CHECK kısıtı yok. `OUTPUT INTO` buna izin vermiyor, kayıtlar da ilk yazıldıklarında
  denetlenmişti. Bağlantılar düz kimlik olarak durur.
- 10 yıldan eski bir idempotency anahtarı ya da kart referansı tekrar kullanılırsa yeni bir istek sayılır. Bu anahtarların
  ömrü dakikalarla ölçülür, sonucu yok.
- Arşivin kendisinin ne zaman imha edileceği bankanın imha politikasına bağlıdır ve burada otomatikleştirilmedi.
