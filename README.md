# Git Kontrol

Bir klasördeki **tüm git repolarını tek ekranda** gösteren küçük bir Windows uygulaması. Hangi repoda pull eksik, hangisinde commit ya da push bekleyen iş var, nerede çakışma riski var; hepsini listeler ve toplu halde pull / commit / push yapmanızı sağlar.

Tek bir `.exe`, kurulum gerektirmez.

**İndir:** [Son sürüm (GitKontrol.exe)](https://github.com/erkinavcii/GitKontrol/releases/latest)

## Özellikler

### Pull kontrolü
- Seçtiğiniz ana klasörü (ve alt klasörlerini) tarar, iç içe olanlar dahil bütün repoları bulur.
- **Kontrol et (fetch):** tüm repolarda aynı anda `git fetch` yapar; her repo için dal, geride/ileride commit sayısı ve yerel değişiklikleri gösterir.
- **Toplu pull:** işaretli repoları ya da pull gereken repoların hepsini çeker. Pull her zaman `--ff-only` ile yapılır: merge commit'i oluşturmaz, yerel değişikliğinizi ezmez.
- **Çakışma algılama:**
  - Pull'dan *önce*: aynı dosya hem sizde (commit edilmemiş) hem uzakta değişmişse "çakışma riski" uyarısı.
  - Pull *başarısız olursa*: sebebi anlaşılır Türkçe ile (yerel değişiklik çakışıyor, takip edilmeyen dosya aynı adda, dallar ayrışmış, oturum gerekli…) ve ilgili dosyalar.
  - Yarım kalmış merge / rebase ve çözülmemiş çakışmalı dosyalar.

### Commit + push
- Değişen dosyaları kutucuklu listeden seçip yalnızca onları commit edebilirsiniz; seçili dosyanın farkı (diff) yanda renkli görünür.
- `.env`, anahtar/sertifika dosyaları ve 100 MB üstü dosyalar varsayılan olarak **seçili gelmez**.
- Uzakta yeni commit varsa push'tan önce `pull --rebase` ile alır; çakışma çıkarsa rebase'i otomatik **geri alır**, commit'iniz yerelde kalır.
- Çakışma işaretleri (`<<<<<<<`) duran dosyalar varken commit'e izin vermez.
- **Push bekleyenlerin hepsini push et:** onay listesi gösterip toplu push yapar.
- Push hatalarını açıklar: uzakta yeni commit var, dosya çok büyük, GitHub gizli anahtar tespit etti, dal korumalı vb.

### Dosya commit durumu
- Bir ya da birden çok dosya, bir klasör ya da **tüm repolar** için her dosyanın durumunu listeler: commit'li mi, değiştirilmiş mi, hiç commit edilmemiş mi, `.gitignore` ile yok mu sayılıyor, push edilmiş mi, uzakta değişmiş mi.
- Seçilen dosyanın commit geçmişini ve her commit'in push edilip edilmediğini gösterir.
- Listeden dosya seçip doğrudan commit + push yapılabilir. Dosya/klasörleri pencereye sürükleyip bırakabilirsiniz.

### Diğer
- Sağ tık menüsü: VS Code'da aç, klasörü aç, terminalde aç.
- Seçilen ana klasör `GitKontrol.json` dosyasında hatırlanır (exe ile aynı klasörde).

## Gereksinimler
- Windows 10/11
- [Git for Windows](https://git-scm.com/download/win) (`git` PATH'te olmalı)
- [.NET 9 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/9.0)

## Kullanım
`GitKontrol.exe`'yi repolarınızın bulunduğu ana klasöre koyup çalıştırın; varsayılan olarak bulunduğu klasörü tarar. Başka bir klasör için **Klasör değiştir…** düğmesini kullanın.

Şifre/token isteyen repolarda uygulama giriş penceresi açmaz, "kimlik doğrulama gerekli" der. O repoda bir kez terminalden `git pull` / `git push` yapıp oturum açmanız yeterlidir.

## Derleme
.NET 9 SDK ile:

```powershell
dotnet publish -c Release -o publish
```

Çıktı: `publish\GitKontrol.exe` (tek dosya, yaklaşık 200 KB).

## Lisans
[MIT](LICENSE)
