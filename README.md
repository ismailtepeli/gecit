# Geçit

Discord bağlantısının DPI tarafından kesilmesini önleyen küçük bir Windows uygulaması. C# / .NET 10 ile yazıldı; dış bağımlılığı yok, sürücü ve yönetici izni istemez.

*A small Windows tray app that keeps Discord reachable behind DPI-based blocking. It runs a local proxy in user mode: no driver, no admin rights, no VPN.*

## Kullanım

1. [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) kurun.
2. Bu depoyu indirin ya da klonlayın.
3. `kur.cmd` dosyasına çift tıklayın.

Geçit `%LOCALAPPDATA%\Programs\Gecit` klasörüne kurulur, masaüstüne ve Başlat menüsüne kısayol koyar, Windows ile başlar ve saatin yanındaki bildirim alanında durur.

- Kısayol ya da simgeye çift tıklama Discord'u açar.
- Discord kendi simgesinden açılırsa Geçit 5 saniye içinde fark edip kendi üzerinden yeniden başlatır.
- Simgeye sağ tık: tarayıcı desteği, Windows ile başlatma, bağlantı testi, günlük, çıkış.
- Kodu değiştirince `kur.cmd` çalışan sürümü kapatıp yenisini kurar.

Kaldırma: menüden "Windows ile başlat" işaretini kaldırıp çıkın, klasörü ve iki kısayolu silin.

Konsol sürümü geliştirme için duruyor: `baslat.cmd`, `test-et.cmd`, `baslat.cmd --yardim`.

## Nasıl çalışıyor

| Engel | Çözüm | Kod |
|---|---|---|
| ISS, DNS cevabını değiştiriyor | Sırayla: HTTPS üzerinden DNS, 53 dışı porttan DNS, Windows'un DNS'i. Sahte cevaplar elenir | `Resolver.cs`, `DnsSources.cs` |
| DPI, ClientHello'daki alan adını okuyup bağlantıyı kesiyor | ClientHello, DPI'ın yanlış okuyacağı ama sunucunun doğru birleştireceği şekilde gönderilir | `Strategy.cs`, `Sender.cs` |
| Hangi yöntemin geçtiği hatta göre değişiyor | Test çalışanları `%LOCALAPPDATA%\Gecit\yontemler.txt` dosyasına yazar; kesilen bağlantıda sıradaki denenir | `StrategyMemory.cs` |

Yöntemler:

| Ad | Ne yapar |
|---|---|
| `baslik` | TCP'yi, alan adından önceki bir extension başlığının ortasında keser |
| `ters-*` | İlk parçayı TTL=1 ile yollar; yolda düşer, TCP yeniden yollar, parçalar ters sırada varır |
| `oob-*` | Araya sunucunun atacağı bir "acil" bayt koyar |
| `sahte-N` | Önce N durak sonra düşen, zararsız adlı sahte ClientHello yollar (yalnızca Windows) |
| `tcp-coklu`, `kayit-sni` | Düz TCP / TLS kaydı bölme. Başka ISS'ler için duruyor |

26.12.2026 Superonline (Windows) testi: `oob-bas`, `oob-sni` ve `ters-oob` geçti, diğerleri geçmedi.

Tek bir hatta denendi; başka ISS'lerde ya da bölgelerde sonuç farklı olabilir. Test çıktınızı issue olarak paylaşabilirsiniz (içinde kişisel bilgi yoktur, yalnızca DNS cevapları ve süreler vardır).

Şifreleme uçtan uca Discord ile kalır; proxy içeriği göremez ve sertifika kurmaz. VPN değildir: IP adresiniz gizlenmez.

## Windows ayarları

Discord'un güncelleyicisi yalnızca Windows'un kullanıcı proxy ayarını okuyor. Bu yüzden Geçit bu ayarı Discord açılırken kısa süreliğine (en fazla 1 dakika) `127.0.0.1:8881` yapar ve eski haline döndürür. Yedek: `%LOCALAPPDATA%\Gecit\onceki-ayarlar.txt`. Geçit çökerse bir sonraki açılışta geri yüklenir.

## Sınırlar

- Sesli sohbetin ses verisi UDP ile doğrudan gider, bu proxy'den geçmez. ISS onu da engellerse bu araç yetmez.
- Discord güncellenip kendini yeniden başlatırsa proxy ayarını kaybedebilir. Discord'u kapatıp `baslat.cmd`'yi yeniden çalıştırın.

## Testler

`dotnet test tests/Gecit.Tests`: gerçek bir TLS sunucusunun önüne üç farklı davranışta sahte DPI koyar.

## Teşekkür

- [Xetera](https://xetera.dev/article/post-quantum-crypto-is-breaking-gov-censors): Superonline DPI ölçümleri
- [ByeDPI](https://github.com/hufrea/byedpi) (MIT, © 2024 hufrea): OOB, ters sıra ve sürücüsüz sahte paket teknikleri
- [GoodbyeDPI](https://github.com/ValdikSS/GoodbyeDPI): bu alandaki asıl proje

## Not

Discord Inc. ile bir bağlantısı yoktur. Bulunduğunuz yerdeki kurallara uymak kullanıcının sorumluluğundadır.

Lisans: [MIT](LICENSE)
