# Tasklog

Şəxsi to-do app. Funksiyalar:

- prioritet və son tarix, kateqoriya və teqlər;
- sahələr (Sağlamlıq, İdman, Təhsil): öz səhifəsi olan kateqoriyalar;
- alt tapşırıqlar və təkrarlanan tapşırıqlar;
- **avtomatik dəyişiklik tarixçəsi**;
- gündəlik jurnal və statistika.

Bir şifrə ilə qorunur, istənilən cihazdan brauzerdə açılır.

| Hissə    | Texnologiya |
|----------|-------------|
| Backend  | ASP.NET Core (.NET 10) Minimal API, EF Core, PostgreSQL |
| Frontend | React 19 + TypeScript, Vite, TanStack Query, React Router |
| Hosting  | Bir Docker container (API + React), Render (pulsuz) + Neon PostgreSQL (pulsuz) |

## Cloud-a deploy (pulsuz)

Bu addımlar bir dəfə edilir. Sonra `main`-ə hər push CI keçəndən sonra deploy olunur (5-ci addım).

1. **GitHub.** Kodu repo-ya push et. İlk push-da GitHub Actions EF Core migration-ı yaradıb repo-ya commit edir. CI yaşıl olana qədər gözlə.
2. **Neon** ([neon.com](https://neon.com)): proyekt yarat, region **AWS Europe (Frankfurt)** olsun. Dashboard-da **Connect** düyməsini bas, **Connection pooling-i söndür** və connection string-i kopyala (`postgresql://…`).
3. **Render** ([render.com](https://render.com)): **New → Blueprint** seç və bu repo-nu göstər. Render `render.yaml`-ı oxuyub iki dəyər soruşacaq:
   - `ConnectionStrings__Default` — Neon-dan kopyaladığın connection string;
   - `Auth__Password` — girişdə istifadə edəcəyin şifrə (ən azı 10 simvol).
4. Deploy bitəndə Render `https://tasklog-xxxx.onrender.com` kimi bir link verəcək. Linki aç və şifrə ilə daxil ol.
5. **Deploy Hook.** Deploy Render-in öz avtomatik deploy-u ilə yox, CI bütün yoxlamalardan keçəndən sonra **Deploy Hook** ilə gedir (yoxlanmış commit göndərilir; PR-larda deploy yoxdur).
   Render → servis → **Settings → Deploy Hook** linkini kopyala, GitHub → repo → **Settings → Secrets and variables → Actions**-da `RENDER_DEPLOY_HOOK_URL` adlı secret kimi əlavə et; secret yoxdursa CI deploy etmir.
   Render-in öz auto-deploy-u söndürülüb (`render.yaml`-da `autoDeployTrigger: off`), deploy yalnız CI-dan gedir.

**Pulsuz planın şərtləri:**
- Render 15 dəqiqə istifadə olunmayanda app-i yatırır. Yatandan sonra ilk açılış ~1 dəqiqə çəkir, sonra normal sürətlə işləyir. Data Neon-dadır, ona görə yatmaq heç nəyi itirmir.
- Neon pulsuz planda 1 GB yer verir. Bu app üçün bu, uzun illər deməkdir.
- Neon pulsuz planda yalnız son 6 saatı bərpa edə bilir. Əsl backup **Tarixçə və jurnal → "Bütün datanı yüklə"** düyməsidir: hər şey bir JSON faylına yüklənir. Bu faylı public repo-ya və ya GitHub Actions artifact-ına qoyma — public repo-nun artifact-larını GitHub-a daxil olmuş istənilən şəxs yükləyə bilər.

**App-i oyaq saxlamaq (istəyə görə).** UptimeRobot kimi bir xidmətdə `https://<app>.onrender.com/health` üçün hər 5–10 dəqiqədən bir yoxlama qur. Render-in ayda 750 pulsuz saatı bir servisin 24/7 işləməsinə çatır. `/health` database-ə toxunmur, ona görə Neon yatmağa davam edir və onun pulsuz compute saatları xərclənmir. **`/health`-ə database yoxlaması əlavə etmə.**

**Şifrəni dəyişmək:** Render → Environment bölməsində `Auth__Password`-u dəyiş. Bütün cihazlardakı köhnə girişlər avtomatik etibarsız olur.

## Telegram botu

Telefonda bota yazdığın hər sətir Tasklog-da tapşırığa çevrilir. Bot səhər 08:30-da bu günün planını, axşam 21:00-da xülasəni göndərir. Düymələrlə tapşırığı tamamlamaq və ya sabaha keçirmək olur. Bot istəyə bağlıdır: aşağıdakı dəyərlər daxil edilməyibsə, app əvvəlki kimi işləyir.

**Qurmaq (bir dəfə):**

1. Telegram-da **@BotFather**-ə yaz → `/newbot` → bota ad ver. BotFather sənə **token** verəcək (`123456789:AA…` kimi).
2. Telegram-da **@userinfobot**-a yaz. O, sənin **user id**-ni göstərəcək (yalnız rəqəmlər).
3. Webhook üçün təsadüfi bir **secret** yarat. Kompüterdə PowerShell-də:
   ```powershell
   [guid]::NewGuid().ToString('N') + [guid]::NewGuid().ToString('N')
   ```
   (Git Bash-də: `openssl rand -hex 32`.) Yalnız `A-Z a-z 0-9 _ -` simvolları olmalıdır, 256 simvoldan uzun olmamalıdır.
4. **Render → tasklog → Environment** bölməsində bu açarları əlavə et:

   | Açar | Dəyər |
   |---|---|
   | `Telegram__BotToken` | 1-ci addımdakı token |
   | `Telegram__AllowedUserId` | 2-ci addımdakı user id |
   | `Telegram__WebhookSecret` | 3-cü addımdakı secret |
   | `Telegram__PublicUrl` | app-in linki, məs. `https://tasklog-xxxx.onrender.com` |
   | `Telegram__TimeZone` | istəyə görə; boşdursa `Asia/Baku` |

   **Save** bas — Render app-i yenidən deploy edəcək. App açılanda bot özünü Telegram-a qeyd edir (webhook).
5. Bota `/start` yaz. Bot salam verir və bundan sonra səhər/axşam mesajlarını bu söhbətə göndərir.
6. (İstəyə görə) @BotFather → `/setcommands` → botu seç və yaz:
   ```
   bugun - Bu günün işləri
   plan - Günün planı
   indi - İndi nə edim?
   calendar - Google Calendar
   ```

**Tokeni heç vaxt chat-ə, koda və ya commit-ə yazma.** Yalnız Render-in Environment bölməsinə. Token yayılıbsa, @BotFather → `/revoke` ilə yenisini al və Render-də dəyiş.

**İstifadə:**
- **Adi mətn** — hər boş olmayan sətir bir tapşırıqdır, [sürətli əlavə](#sürətli-əlavə) işarələri ilə (`Hesabat hazırla sabah 15:00 !yüksək @İş`). Bir mesajda ən çox 20 sətir. Hər tapşırığın altında düymələr: **✅ Bitdi**, **⏭️ Sabah**, **↩️ Geri al** (silir; tarixçədə qalır) və növ düyməsi **🎯 Dərin** / **⚡ Vacib**.
- **/bugun** — gecikənlər və bu günün açıq işləri; hər birinin yanında ✅ düyməsi.
- **/plan** — günü yenidən planlayır və planı göstərir (bax: [Avtomatik plan](#avtomatik-plan)).
- **/indi** — indi nə edim: planda indi gedən blok, yoxdursa növbəti blok; plan yoxdursa ilk gecikən iş, o da yoxdursa bu günün ən erkən işi.
- **/calendar** — Google Calendar qoşulubmu, son oxunma, qoşmaq linki və **🔌 Bağlantını kəs** düyməsi (bax: [Google Calendar](#google-calendar)).
- **08:30** — günü planlayır, sonra səhər brifinqi (planla birlikdə). **21:00** — axşam xülasəsi və **⏭️ Qalanları sabaha keçir** düyməsi (özü heç nəyi keçirmir).

Bot yalnız `Telegram__AllowedUserId`-dəki istifadəçiyə cavab verir. Başqaları heç bir cavab almır.

**Səhər/axşam mesajlarının vaxtında gəlməsi üçün app oyaq olmalıdır** (yuxarıdakı UptimeRobot `/health` ping-i). App yatmış olsa, mesaj app oyananda gəlir: səhər brifinqi 12:00-a qədər, axşam xülasəsi gecə yarısına qədər. Bot database-ə yalnız mesaj gələndə və göndəriş vaxtı baxır, ona görə Neon yatmağa davam edir.

## Google Calendar

İstəyə görə. Qoşulanda:

- Planlama təqvimdəki görüşləri **məşğul vaxt** sayır: blok görüşün üstünə düşmür (ətrafında 5 dəq boşluq). Ləğv olunmuş, "boş" (Free) işarələnmiş, bütün günlük və sənin imtina etdiyin görüşlər sayılmır.
- Planın blokları təqvimə hadisə kimi yazılır: `🎯 Hesabat` (göy), `⚡ Banka zəng` (sarı) və ya Adi iş üçün `Paltar yu` (boz, işarəsiz), xatırlatmasız, təsvirdə Tasklog linki. Blok dəyişəndə hadisə də dəyişir, blok silinəndə hadisə də silinir. Tamamlanan işin hadisəsi qalır, adının əvvəlinə `✅` gəlir (yenidən açanda götürülür).
- **Bloku təqvimdə silsən**, Tasklog bunu "bu blok lazım deyil" kimi başa düşür: işin bu günkü bloku silinir, hadisə yenidən yaradılmır. `/plan` bunu `bloku təqvimdə silinib` kimi göstərir. Növbəti planlama (08:30 və ya yenə `/plan`) işi təzədən yerləşdirə bilər. Hadisəni başqa günə sürüşdürsən, o, blokun vaxtına qaytarılır.
- Gün ərzində (08:30–21:00) **hər 20 dəqiqədən bir** yeni görüşlərə baxılır. Yeni görüş bir bloka düşübsə, **yalnız həmin blok** başqa yerə keçir, digərləri yerində qalır. Kilidli blok və Adi işin bloku görüşün üstünə düşsə də yerində qalır, bildiriş gəlmir. Blok 2 saat ərzində başlayırdısa (və ya artıq başlamalı idisə), Telegram-a yazılır: `📅 Yeni görüş: 13:00–14:00. 🎯 Hesabat 15:00–16:30-a keçdi.` Toqquşma yoxdursa, database-ə heç bir sorğu getmir (Neon yatmağa davam edir).
- **/plan** və səhər brifinqi görüşləri də göstərir: `11:00–12:00 📅 Komanda görüşü`. Görüş adları hər dəfə Google-dan oxunur, serverdə saxlanmır və loglanmır.
- **Saytda** görüşlər Plan cədvəlində boz blok kimi görünür (baxmaq olur, dəyişmək olmur). Google oxunmasa, sonuncu oxunan görüşlər qırıq xətli çərçivə ilə qalır və üstdə **Yenidən qoş** düyməsi çıxır. Bunun üçün bu günün görüşləri **yalnız sənin brauzerində** (`localStorage`) saxlanır; növbəti gün və ya çıxış edəndə silinir.
- Google-da xəta olsa, plan yenə qurulur (görüşlərsiz) və `⚠️ Google Calendar oxunmadı, görüşlər nəzərə alınmayıb` sətri görünür. Təqvimə yazmaq alınmasa, növbəti planlama çatışmayanı düzəldir.

Açarlar yoxdursa, app əvvəlki kimi işləyir: Google-a heç bir sorğu getmir.

**Qurmaq (bir dəfə).** Google-un **Personal mode**-u ilə: client yalnız sənin öz hesabın üçündür. Google yoxlaması lazım deyil və bağlantı 7 gündən bir kəsilmir.

1. [console.cloud.google.com/auth/overview/personal](https://console.cloud.google.com/auth/overview/personal) aç. Layihə seç və ya yenisini yarat (məs. `Tasklog`).
2. **Application type:** **Web application**.
3. **Authorized redirect URI**-yə dəqiq bunu yaz (öz app linkinlə, sonunda `/` olmadan):
   ```
   https://tasklog-xxxx.onrender.com/api/calendar/callback
   ```
4. **Terms**-i qəbul et → **Continue**. **Client ID** və **Client secret** görünəcək. **Hər ikisini dərhal kopyala: secret bir də göstərilmir.** (İtirsən, həmin client-də yeni secret yarat.)
5. **APIs & Services → Library** → **Google Calendar API**. Avtomatik aktiv olmayıbsa, **Enable** bas.
6. **Data Access** bölməsində bu scope-u əlavə et:
   ```
   https://www.googleapis.com/auth/calendar.events.owned
   ```
   Bununla Tasklog yalnız öz yaratdığı hadisələri dəyişə bilir. Qalan görüşləri yalnız oxuyur.
7. **Render → tasklog → Environment** bölməsində bu 2 açarı əlavə et və **Save** bas:

   | Açar | Dəyər |
   |---|---|
   | `Google__ClientId` | 4-cü addımdakı Client ID (`….apps.googleusercontent.com`) |
   | `Google__ClientSecret` | 4-cü addımdakı Client secret |

   Link `Telegram__PublicUrl`-dan götürülür. Bot qurulmayıbsa, `App__PublicUrl` açarına app-in linkini yaz. Açarlardan biri səhvdirsə, Calendar sönülü qalır və logda bunun səbəbi yazılır (açarın dəyəri yox).
8. Telegram-da **/calendar** yaz və linki aç. Tasklog-a daxil olmamısansa, əvvəl giriş soruşulur. Sonra Google icazə istəyir. İcazə verəndən sonra saytda "Google Calendar qoşuldu" yazılır, Telegram-a `✅ Google Calendar qoşuldu` gəlir. Bu gün üçün plan artıq varsa, onun blokları dərhal təqvimə yazılır.

**Secret-i heç vaxt chat-ə, koda və ya commit-ə yazma.** Yalnız Render-in Environment bölməsinə.

**Ayırmaq:** Telegram-da **/calendar** → **🔌 Bağlantını kəs** → **Bəli**. Bu günün və gələcəyin Tasklog blokları təqvimdən silinir, keçmiş günlərin hadisələri qalır, sonra bağlantı kəsilir. Planın özü dəyişmir. Saytda daxil olmusansa, `POST /api/calendar/disconnect` eyni işi görür. Girişi Google hesabında ([myaccount.google.com/connections](https://myaccount.google.com/connections)) silsən də olar: Tasklog bunu növbəti oxunuşda görür, saxlanmış açarı silir və Telegram-a bir dəfə `Google Calendar bağlantısı kəsildi, yenidən qoş: …` yazır. Bu halda təqvimdəki hadisələr qalır.

## Lokal inkişaf

Lazım olanlar: .NET 10 SDK, Node.js 22+, Docker.

```bash
docker compose up -d db                 # PostgreSQL
cd backend/Tasklog.Api && dotnet run    # http://localhost:5080, şifrə: dev
cd frontend && npm install && npm run dev   # http://localhost:5173
```

Bütün app-i lokal olaraq bir container kimi işə salmaq üçün: `docker compose up --build`. Ünvan `http://localhost:8080`, şifrə `local-password`.

**Testlər.** PostgreSQL lazımdır, ona görə əvvəlcə `docker compose up -d db` et:
- `dotnet test` — backend: inteqrasiya testləri real app və real PostgreSQL ilə işləyir;
- `cd frontend && npm test` — frontend.

**Yeni migration.** Model dəyişəndə:

```bash
dotnet tool install --global dotnet-ef   # bir dəfə
cd backend/Tasklog.Api
dotnet ef migrations add <Ad>
```

CI model ilə migration-ların uyğun olub-olmadığını yoxlayır.

## Necə işləyir

### Avtomatik tarixçə (log)

Endpoint-lərin heç biri log yazmır. Log-u `Data/ActivityLogInterceptor.cs` yazır. Bu, EF Core `SaveChangesInterceptor`-udur:

1. Hər `SaveChanges`-dən əvvəl change tracker-də nəyin dəyişdiyinə baxır.
2. Task və subtask dəyişikliklərini `ActivityEntry` sətirlərinə çevirir. Hər sətirdə hansı sahənin dəyişdiyi, köhnə və yeni dəyəri olur.
3. Bu sətirlər həmin transaction-da yadda saxlanır.

Log-un task-a foreign key-i yoxdur, ona görə də tapşırıq silinəndə tarixçəsi qalır.

> `ExecuteUpdate` / `ExecuteDelete` change tracker-dən keçmir. Onları task və subtask üçün istifadə etmə, yoxsa həmin dəyişikliklər log-a düşməz.

### Giriş

Tək istifadəçi və bir şifrə var (`Auth__Password`):

- Giriş HttpOnly, `SameSite=Strict` cookie ilə saxlanır. Cookie 30 gün etibarlıdır və hər istifadədə uzanır.
- Cookie-ni şifrələyən açarlar (ASP.NET Data Protection) database-də saxlanır. Ona görə də app yatıb oyananda giriş itmir.
- Login cəhdləri dəqiqədə 10-la məhdudlaşdırılıb.
- Şifrə dəyişəndə köhnə cookie-lər rədd olunur.

### Server oyananda
Pulsuz server yatıbsa, oyanması bir dəqiqəyə qədər çəkir. 1.5 saniyə cavab gəlməsə, sayt **bu gün** sonuncu yüklənmiş "Bu gün" ekranını göstərir (`Server oyanır… son görünüş 10:38`). Baxmaq və işi tamamlamaq olur; tamamlama server oyananda göndərilir. O vaxta qədər `N dəyişiklik gözləyir` yazılır və səhifəni bağlayanda və ya yeniləyəndə brauzer xəbərdarlıq edir: gözləyən dəyişiklik yalnız yaddaşdadır, səhifə bağlansa itir. Qalan düymələr müvəqqəti söndürülür. Bu məlumat brauzerdə (`localStorage`) qalır, çıxış edəndə və ya giriş bitəndə silinir.

### Sahələr
Sahə öz səhifəsi olan kateqoriyadır: adı və rəngi kateqoriyadan gəlir, üstəlik ikonu var. İstənilən kateqoriyanı sahə etmək olar ("Sahə əlavə et"). "Sahə olmaqdan çıxar" yalnız sahəni götürür, kateqoriya və işlər qalır. Sahə olan kateqoriyanı silmək olmur, əvvəl sahə ləğv edilməlidir.

İlk üç sahəni (Sağlamlıq, İdman, Təhsil) açılışda **bir dəfə** işləyən addım yaradır (`Data/DataSteps.cs`). İşlədiyi `DataSteps` cədvəlində qeyd olunur, ona görə sonra sahəni ləğv etsən və ya kateqoriyanın adını dəyişsən, restart onu geri qaytarmır.

`1/5` kimi rəqəm: bu gün edilən / bu günün bütün işləri. Əvvəlki günlərdən qalan açıq işlər bura daxil deyil ("Bu gün" başlığındakı kimi).

### Planlar: kurs və rutin
Plan sahədəki təkrarlanan öhdəlikdir. **Kurs** müəyyən sayda dəfədən sonra bitir ("Dərman kursu", 30 gün), **rutin** bitmir ("Səhər su"). Hər plan günü bir tapşırıq yaranır və "Bu gün"ə özü düşür: sabit saatlı iş kilidli blokla, "gün ərzində" olan isə bloksuz (avtoplan ona boş vaxt tapır).

- **Yalnız bu günün işi yaranır** (`Features/Plans/PlanDays.cs`). Dövri iş yoxdur: gün dəyişəndən sonra ilk sorğu (sayt, Telegram və ya səhər brifi) keçmiş günləri bağlayır və bu günün işini yaradır. Gün dəyişməyibsə, bazaya sorğu getmir. Server bir neçə gün yatıbsa, hər plan günü bir dəfə bağlanır.
- **Buraxılan gün:** "Keç" seçilibsə, edilməmiş iş silinir və gün kursun bir dəfəsi sayılır; "Sabaha keçir" seçilibsə, eyni iş növbəti plan gününə keçir və kurs uzanır.
- **Plan işi başqa günə əllə keçmir**, bunu yalnız "Buraxılanda" ayarı idarə edir: son tarixi başqa günə dəyişən sorğu 409 alır (eyni gün daxilində saat dəyişə bilər), botda belə işin **⏭️ Sabah** düyməsi yoxdur və **⏭️ Qalanları sabaha keçir** onu atlayır, saytda tarixi yalnız oxunur.
- **Fasilə** günləri sayılmır. Planı silmək edilmiş işləri silmir, onlar adi iş kimi qalır. Planı olan sahəni ləğv etmək olmur.
- Plan işləri avtoplanın gündəlik limitinə sayılmır, Google Calendar-a yazılmır, sistemin onları yaratması, silməsi və köçürməsi tarixçədə görünmür.
- Günlərin sayılması serverdə (`PlanRules.cs`) və saytda (`lib/plans.ts`) eynidir; hər ikisi `shared/plan-schedule-cases.json` ilə yoxlanır.

### Vaxt zonaları

- Bazada bütün tarixlər UTC-dir.
- Brauzer öz vaxt zonasını `X-Time-Zone` header-i ilə göndərir (`Asia/Baku`).
- Server bu zonanı istifadəçinin "gün"ünə bağlı hesablamalarda işlədir: təkrarlanan tapşırığın növbəti tarixi, gün üzrə statistika və vərdiş seriyası.

### Təkrarlanan tapşırıqlar

Təkrarlanan tapşırığı tamamlayanda növbəti nüsxə yeni tapşırıq kimi yaradılır. Bütün nüsxələrin `SeriesId`-i eyni olur, vərdiş statistikası da buna əsasən hesablanır. Gecikmiş tapşırığı gec tamamlasan, növbəti nüsxə keçmiş tarixə yox, gələcəyə düşür.

### Sürətli əlavə

Sürətli əlavə sətrində bu işarələr tanınır:

| Yazırsan | Nə olur |
|----------|---------|
| `#teq` | teq |
| `!yüksək` / `!orta` / `!aşağı` | prioritet |
| `@İş` | kateqoriya |
| `bu gün` / `sabah` / `birigün` / `20.11` | gün |
| `15:00` | saat |
| `hər gün` / `iş günləri` / `hər həftə` / `hər ay` | təkrar |
| `~dərin` / `~derin` | 🎯 dərin fokus işi (yoxsa ⚡ vacib iş) |
| `~45dəq` / `~45deq` / `~45d` | müddət, dəqiqə |
| `~1s30dəq` / `~1s30deq` / `~1saat30dəq` / `~2s15d` | müddət, saat və dəqiqə |
| `~2saat` / `~2s` / `~1.5saat` / `~1,5saat` | müddət, saat (5 dəq – 8 saat; bu aralıqdan kənar yazı başlıqda qalır) |

Eyni parser serverdə də var (Telegram botu üçün): `QuickAddParser.cs`. İkisi də `shared/quick-add-cases.json`-dakı eyni hallarla test olunur. Parser-i dəyişəndə hər ikisini dəyiş və o fayla yeni hal əlavə et.

### Avtomatik plan

Hər tapşırığın **növü** var: **⚡ Vacib iş** (qısa məcburi iş: zəng, bank, forma; default) və ya **🎯 Dərin fokus** (uzun, sakit blok istəyən iş), ya da **Adi** (qalan hər şey; ikonsuz). İstəyə görə **müddət** (5–480 dəq): yazılmayıbsa 🎯 üçün 90, ⚡ və Adi üçün 30 dəqiqə sayılır. **Adi işi avtoplan özü qoymur**: onu plana yalnız sən qoyursan ("Plana qoy").

Plan hər gün **08:30**-da səhər brifinqindən əvvəl (bot qoşulubsa), **/plan** yazanda və saytda **Günü planla** / **Planı yenilə** basanda qurulur (sayt üçün bot lazım deyil). Arxa fonda dövri yenidən planlama yoxdur (yalnız Google Calendar qoşulubsa, yeni görüşə düşən blok köçürülür: bax [Google Calendar](#google-calendar)). Qaydalar:

- Yalnız son tarixi bu günün sonuna qədər olan açıq işlər planlanır (gecikənlər də). Tarixsiz işlər planlanmır.
- Sıra: gecikənlər → prioritet (yüksəkdən) → daha erkən son tarix → daha köhnə iş.
- Yeni blok yalnız gündə **2 🎯** və **3 ⚡** blokdan az olanda qoyulur; artıq iş vaxtsız qalır ("limit"). Kilidli və mövcud bloklar limitə sayılır, amma **mövcud blok limitə görə heç vaxt çıxarılmır**.
- 🎯 üçün pəncərələr bu sırayla: 10–15, 15–21, 09–10. ⚡ üçün: 15–18, 09–10, 18–21, sonra 10–15-dəki boşluqlar.
- 🎯 blokdan sonra 15 dəq, ⚡ blokdan sonra 5 dəq fasilə; məşğul vaxtın (görüşün) ətrafında 5 dəq boşluq.
- Blok keçmişdə başlamır: ən tez indi, 15 dəqiqəyə yuxarı yuvarlaqlaşdırılmış (13:07 → 13:15).
- Son tarixin saatı varsa (23:59 deyil), blok ondan əvvəl bitməlidir; yer yoxdursa iş "son tarixdən əvvəl vaxt yoxdur" səbəbi ilə vaxtsız qalır.
- **Sabitlik:** yenidən planlayanda başlamış bloklara və hələ keçərli olan gələcək bloklara toxunulmur; yalnız yeni, bloku olmayan və ya bloku toqquşan işlər yerləşdirilir.
- **Plana qoy** (saytda): bir işi bu günün planına qoyur: avtoplan kimi növün öz pəncərələrinə sırayla baxır (Adi: 09–21) və ən tez boş yeri seçir. Gündəlik limitə baxmır, görüşlər, digər bloklar və son tarix isə nəzərə alınır. Tarixsiz və ya gecikən işin son tarixi bu günə keçir (saatı qalır).
- **Kilid** (saytda "Kilidlə"): kilidli bloku nə planlama, nə də yeni görüş tərpədir. Növ dəyişəndə blok qalır, müddət dəyişəndə yalnız sonu dəyişir. İş başqa günə keçəndə blok silinir, kilid açılır. Kilid tarixçəyə yazılır.
- **Tamamlanan işin bloku qalır** (günün qeydi kimi, cədvəldə üstüxətli), amma vaxt tutmur və limitə sayılmır. Tamamlamaq heç nə planlamır. Yenidən açanda blok yerindədir; bu arada vaxtını başqa iş tutubsa, növbəti planlama düzəldir (kilidli və Adi bloklar isə üst-üstə qalır). Təkrarlanan işin yeni nüsxəsi bloksuz yaranır.
- Köhnə günlərin planı növbəti planlamada təmizlənir.
- İşin **növü, müddəti və ya son tarixi** həqiqətən dəyişəndə (saytda, botun 🎯/⚡ düyməsi, **⏭️ Sabah**, axşamkı **Qalanları sabaha keçir**) onun köhnə bloku silinir (kilidli, Adi və tamamlanmış işlərdən başqa). Bu gün üçün plan artıq varsa, yalnız həmin iş dərhal yeni blok alır: digər bloklar yerində qalır və limitə sayılır, bloku olmayan işlər növbəti planlamanı (08:30 və ya /plan) gözləyir. Plan yoxdursa, heç nə planlanmır. Eyni dəyər göndəriləndə heç nə dəyişmir.
- Plan sahələri tarixçəyə yazılmır və tapşırığın "dəyişdirilmə" vaxtını dəyişmir.

Bütün rəqəmlər `Planner` konfiqurasiya bölməsindən dəyişdirilə bilər (default-lar kodda: `PlannerOptions.cs`), məs. Render-də `Planner__MaxDeepPerDay=3` və ya `Planner__QuickWindows=15:00-18:00, 09:00-10:00`. Heç nə yazmaq lazım deyil.

Vebdə: "Bu gün" iki görünüşdədir, **Siyahı** və **Plan** (saat cədvəli; seçim cihazda yadda qalır). Planın yanında (telefonda üstündəki sətirdə) plansız işlər durur. Detal panelində **Növ**, **Təxmini müddət** və **Vaxt** (blokun saatı, kilid və ya "Plana qoy"); siyahıda növ ikonu (hədəf = dərin fokus, ildırım = vacib iş), müddət və planın saatı.

**Plan işləri cədvəldə:** kurs və rutinlərin 15 dəqiqə və daha uzun işi sahəsinin rəngində blokdur, daha qısası sağdakı zolaqda **chip** (dairəsi işi birbaşa tamamlayır). Chip ilə yanaşı düşən blok daralır. Telefonda saat 09:00-dan sonra səhərin bitmiş hissəsi bir sətrə yığılır.

**Saatı dəyiş** (detal panelində, "Vaxt" kartında): bloku olan istənilən işin bu günkü başlama saatını dəyişir, uzunluq qalır, blok kilidlənir. Telefonda və chip-lər üçün saatı dəyişməyin yolu budur.

"Gələcək"in yuxarısındakı **Planlardan** bölməsi növbəti 7 günün plan işlərini proqnoz kimi göstərir: onlar hələ tapşırıq deyil.

**Sürüşdürmə** (yalnız desktop, siçan və ya touchpad): plansız işin kartını cədvələ, mövcud bloku isə başqa saata sürüşdürmək olur. Bu vaxt cədvəl 07:00–23:00 aralığını göstərir. Buraxılan blok **avtomatik kilidlənir**, addım 5 dəqiqədir (37 dəqiqəlik işin bloku 40 dəqiqə olur). Görüşün və ya başqa blokun üstünə qoymaq olar (görüş üçün xəbərdarlıq görünür). `Esc` ləğv edir. "Bu gün" `Telegram__TimeZone` ilə hesablanır.

Məşğul vaxt Google Calendar-dan gəlir (`IBusySource`). Calendar qoşulmayıbsa, heç nə məşğul sayılmır.

## API qısaca

`/api/auth/login`, `/api/telegram/webhook`, `/health`, `/api/calendar/connect` və `/api/calendar/callback` istisna olmaqla hamısı giriş tələb edir (`connect` girişi özü yoxlayır və lazım olsa giriş səhifəsinə göndərir). Webhook-u Telegram çağırır və `X-Telegram-Bot-Api-Secret-Token` header-i ilə yoxlanılır.

| Metod | Yol | Nə edir |
|-------|-----|---------|
| POST | `/api/auth/login`, `/api/auth/logout` · GET `/api/auth/me` | giriş |
| GET | `/api/tasks?status=&categoryId=&tag=&priority=&search=&dueBefore=&dueAfter=&completedAfter=` | siyahı |
| GET | `/api/tasks/counts?todayEnd=&todayStart=` | menyu sayğacları; `todayStart` ilə kateqoriya üzrə bu gün `{done, total}` də |
| POST / PUT / DELETE | `/api/tasks`, `/api/tasks/{id}` | yarat / dəyiş / sil |
| POST | `/api/plan` | bu günü planla |
| POST | `/api/tasks/{id}/place` | "Plana qoy" (alınmasa 409 və mesaj) |
| PUT | `/api/tasks/{id}/block` | bloku əl ilə qoy və kilidlə: `{start, end}` UTC, bu gün, 5 dəqiqəlik addım, 5–480 dəq |
| POST / DELETE | `/api/tasks/{id}/lock` | bloku kilidlə / kilidi aç (blok yoxdursa 409) |
| GET | `/api/planner/settings` | fokus pəncərəsi və növlərin default müddəti |
| POST | `/api/tasks/{id}/complete`, `/api/tasks/{id}/reopen` | tamamla / yenidən aç |
| POST / PATCH / DELETE | `/api/tasks/{id}/subtasks[/{subId}]` | alt tapşırıqlar |
| GET / POST / PUT / DELETE | `/api/categories[/{id}]` | kateqoriyalar (sahə olanı silmək 409) |
| GET / POST / DELETE | `/api/areas[/{id}]` | sahələr; POST: `{categoryId, icon}` və ya `{name, color, icon}` |
| GET / POST / PUT / DELETE | `/api/plans[/{id}]` | kurs və rutinlər; siyahıda `?areaId=`, tək planda bütün günləri də |
| GET | `/api/plans/upcoming?days=7` | sabahdan başlayaraq aktiv planların proqnozu (1–14 gün); tapşırıq yaratmır |
| POST | `/api/plans/{id}/pause` · `/resume` · `/finish` | fasilə ver / davam et / bitir |
| GET | `/api/activity?taskId=&action=&cursor=&limit=` | tarixçə (cursor pagination) |
| GET | `/api/activity/summary?from=&to=` · `/api/activity/export` | gün xülasəsi · CSV |
| GET / PUT | `/api/journal`, `/api/journal/{yyyy-MM-dd}` | gündəlik jurnal |
| GET | `/api/stats?from=&to=` | statistika |
| GET | `/api/export` | bütün data bir JSON faylında (backup) |
| POST | `/api/telegram/webhook` | Telegram botu (bot söndürülübsə 404) |
| GET | `/api/calendar/connect` · `/api/calendar/callback` | Google Calendar-ı qoşmaq (açarlar yoxdursa, bütün `/api/calendar/*` 404) |
| GET | `/api/calendar/status` | `{connected, lastSyncAt, lastError}` |
| GET | `/api/calendar/events?date=yyyy-MM-dd` | o günün görüşləri `{events:[{title,start,end}], lastSyncAt, error}` |
| POST | `/api/calendar/disconnect` | Calendar-ı ayır (bu günün və gələcəyin Tasklog hadisələri təqvimdən silinir) |

## Struktur

```
backend/Tasklog.Api/
  Domain/       entity-lər və enum-lar
  Data/         AppDbContext, ActivityLogInterceptor, DataSteps, connection string
  Common/       TimeZoneResolver, Validation
  Features/     Auth, Tasks, Categories, Areas, Plans, Activity, Journal, Stats, Export, Telegram, Planner
backend/Tasklog.Api.Tests/   inteqrasiya + unit testlər
frontend/src/
  api/          fetch client, tiplər, React Query hook-ları
  lib/          tarix formatları, etiketlər, quick-add parser
  components/   Sidebar, TaskRow, TaskDetail, QuickAdd, ikonlar
  pages/        Login, Tasks, Areas, Area, FinishedPlans, Log, Stats
shared/quick-add-cases.json   hər iki quick-add parser-in ortaq test halları
shared/plan-schedule-cases.json   plan günlərinin ortaq test halları
Dockerfile, render.yaml, docker-compose.yml, .github/workflows/ci.yml
```
