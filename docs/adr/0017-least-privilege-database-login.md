# ADR-0017: API'nin veritabanına en az yetkiyle bağlanması

Durum: Kabul edildi

## Bağlam

Docker Compose'da hem migrator hem API SQL Server'a `sa` ile bağlanıyordu. API'deki tek bir açık, örneğin bir SQL enjeksiyonu ya da
ele geçirilmiş bir bağımlılık, bütün sunucuyu teslim ederdi: başka veritabanları, sunucu ayarları, `xp_cmdshell`. Ayrıca kodun
hiç yapmadığı şeyler, örneğin defterdeki bir satırı değiştirmek ya da temporal tabloların geçmişini kapatmak, veritabanı tarafında
yasak değildi; yalnızca kodun yapmamasına güveniliyordu.

## Karar

- Şemayı değiştiren tek bileşen migrator'dır ve yönetici şifresini yalnızca o bilir.
- API, `fingen_app` rolündeki kendi login'i (`fingen_api`) ile bağlanır. Rol V018 ile kurulur, login'i migrator
  `Database:ApplicationLogin` ayarıyla oluşturur ve her çalışmada şifresini yeniden verir; şifre değiştirmek bir ayar değişikliğidir.
- Rolün yetkisi uygulamanın şemalarındaki satırları okuyup yazmaktan ibarettir. Yetkiler şema düzeyinde verilir, böylece sonraki
  script'lerin eklediği tablolar ve sequence'ler (hesap numaraları) ayrı bir izin istemez.
- Hesap silme, temporal geçmişi kısa süreliğine kapattığı için satır yetkisinden fazlasını ister. Prosedür zaten
  `WITH EXECUTE AS OWNER` ile çalışıyor; role yalnızca onu çağırma izni verilir.
- Defter ve transferler için `UPDATE` ve `DELETE` reddedilir (ADR-0008). Kayda geçmiş bir para hareketini API içinden değiştirmek
  artık mümkün değil. DbUp'ın sürüm tablosu da API için salt okunurdur.
- Entegrasyon testleri API'yi bu rolde bir login ile çalıştırır. Yani her test aynı zamanda API'nin bu yetkilerle işini
  yapabildiğini gösterir, `DatabasePermissionsTests` de yapamadıklarını.

## Sonuçlar

- API ele geçirilse bile şemaya, başka veritabanlarına ve sunucuya dokunamaz, defteri yeniden yazamaz.
- Yeni bir şema eklenirse V018'deki gibi role yetki veren bir script gerekir; unutulursa entegrasyon testleri ilk sorguda kırılır.
- Geliştirmede API veritabanını kendisi güncellediği için yerel bağlantı (Windows kimliği) yetkili kalır. Bu yalnızca geliştirme
  ortamı içindir.
- SQL Server ve RabbitMQ konsolu Compose'da yalnızca `127.0.0.1`'e açılır. Docker'ın yayınladığı bir port aksi halde makinenin
  bağlı olduğu her ağdan, güvenlik duvarını atlayarak erişilebilir olurdu.
