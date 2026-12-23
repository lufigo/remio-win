# remio – Windows

Klient pro Windows: všechny funkce Mac aplikace, vzhled typický pro Windows 11. Stav: etapa 1 (přihlášení, synchronizace, Úkoly), etapa 2 (Poznámky) a etapa 3 (Kalendář a rezervace) schválené 2026-12-23.

Funkce a chování Macu, ze kterých se vychází, popisují [docs/APPLE.md](https://github.com/lufigo/remio/blob/main/docs/APPLE.md) a [docs/CALENDAR.md](https://github.com/lufigo/remio/blob/main/docs/CALENDAR.md) v hlavním repu. Texty v aplikaci se řídí Microsoft Writing Style Guide (velká písmena jen na začátku, krátké popisky).

Rozhodnutí o Windows se zapisují sem s číslem z řady hlavního repa (`D-xxx`).

## Návrh

Obrazovky jsou v [design/](../design/README.md). Styl majitel schválil 2026-12-23. Nakreslené jsou všechny oblasti, které měl návrh Macu; tmavý režim jen u Úkolů, Poznámek a Kalendáře.

## Otevřené

- Ověřit, že Win+Alt+R nepoužívá systém.
- Podpisový certifikát a aktualizátor instalátoru.
- Text rozšíření licenční výjimky (D-119), schválit před prvním vydáním.

## Rozhodnutí
### D-115 – Windows: vzhled, přepínání modulů a technologie
- **Datum:** 2026-12-23
- **Stav:** Platné, uzavírá otevřenou technologii z D-052 pro Windows
- **Kontext:** Před návrhem Windows aplikace, která má mít všechny funkce Mac aplikace.
- **Rozhodnutí:** Nativní WinUI 3 (.NET). Ovládací prvky Windows 11 (Fluent), ale barvy remia: vlastní akcent a barevné dlaždice chytrých seznamů. Moduly Úkoly, Poznámky a Kalendář přepíná úzká lišta vlevo.
- **Alternativy:** čistě systémový vzhled s akcentem Windows, kopie vzhledu Macu; přepínač v postranním panelu jako na Macu, jeden NavigationView; Tauri nad webem.
- **Důsledky:** Čtvrtý samostatný klient, Rust jádra se napojí z .NET. Linux zůstává otevřený. Návrh je v artefaktu na stránce Windows.

### D-116 – Windows: chování po zavření, rychlé zadání a vydání
- **Datum:** 2026-12-23
- **Stav:** Platné, doplňuje D-115
- **Kontext:** Chování, které u Macu řeší D-082 a D-088.
- **Rozhodnutí:** Po zavření posledního okna aplikace běží dál v oznamovací oblasti (v nastavení jde přepnout na ukončení). Globální zkratka rychlého zadání je Win+Alt+R, ve výchozím stavu vypnutá a jde změnit. Vydání přes Microsoft Store i instalátor z GitHubu s vlastními aktualizacemi.
- **Alternativy:** po zavření ukončit; zkratka zapnutá nebo bez výchozí; jen Store nebo jen instalátor.
- **Důsledky:** Instalátor potřebuje podpisový certifikát a aktualizátor. Před stavbou ověřit, že Win+Alt+R nepoužívá systém.

### D-118 – Windows: účet v Microsoft Store a vydavatel
- **Datum:** 2026-12-23
- **Stav:** Platné, pro Windows je to výjimka z D-077 a D-078 (vydavatel BMSL KV, s.r.o.)
- **Rozhodnutí:** Osobní vývojářský účet, vydavatel Filip Šich, název aplikace remio (zatím nezarezervovaný).
- **Alternativy:** firemní účet BMSL KV, s.r.o.
- **Důsledky:** Osobní účet nejde změnit na firemní.

### D-119 – Licence: výjimka i pro knihovny Microsoftu
- **Datum:** 2026-12-23
- **Stav:** Platné, rozšíří D-077
- **Rozhodnutí:** Výjimka podle článku 7 AGPL se rozšíří na knihovny Microsoftu, které aplikace přibaluje (Windows App SDK, .NET), v `remio-win` i `remio-core`.
- **Alternativy:** neřešit.
- **Důsledky:** Text schválí majitel před prvním vydáním.

### D-120 – Windows: oslovení a prémiové přihlášení
- **Datum:** 2026-12-23
- **Stav:** Platné, doplňuje D-115
- **Rozhodnutí:** Česká verze vyká (Mac tyká). Přihlášení má prémiovou variantu jako Mac (`design/WinPrihlaseniPremium*.html`).

### D-121 – Windows: postup po etapách
- **Datum:** 2026-12-23
- **Stav:** Platné
- **Rozhodnutí:** 1) základ, přihlášení, synchronizace, Úkoly, 2) Poznámky, 3) Kalendář a Rezervace, 4) vydání. Po každé etapě porovnání obrazovek s návrhem a schválení majitele.
- **Alternativy:** vše najednou.

### D-122 – Windows: technické volby etapy 1
- **Datum:** 2026-12-23
- **Stav:** Platné, schváleno s etapou 1; uzavírá lokální databázi a knihovny z D-052 pro Windows
- **Rozhodnutí:** Lokální databáze SQLite (`Microsoft.Data.Sqlite`). HLC, UUIDv7 a fractional index jsou vlastní porty, sloučení ověřují sdílené vektory `remio-core/vectors/sync.json`. Tokeny šifruje Windows (DPAPI). Zvýrazňovací barva je z návrhu, ne systémová. Připomínky jsou naplánovaná oznámení Windows, takže zvoní i se zavřenou aplikací; naléhavá je oznámení typu budík místo vlastního okna z návrhu.
- **Alternativy:** vlastní plovoucí okno budíku (zvonilo by jen při běžící aplikaci).
- **Důsledky:** Do běhu v oznamovací oblasti (etapa 4) se změny z jiných zařízení promítnou do zvonění až po otevření aplikace. Sdílení hledá lidi jen podle jména, server podle e-mailu nehledá.

### D-123 – Windows: nativní editor poznámek
- **Datum:** 2026-12-23
- **Stav:** Platné
- **Rozhodnutí:** Editor poznámek je nativní ve WinUI, jako na Androidu a u Apple klientů. Bloky se mapují na `Y.XmlFragment` stejně jako na webu.
- **Alternativy:** webový editor (Tiptap) ve WebView2.
- **Důsledky:** Blokový editor se píše celý, je to hlavní práce etapy 2. Potřebuje most `yrs-bridge` (D-124).

### D-124 – Windows: napojení Rust jader
- **Datum:** 2026-12-23
- **Stav:** Platné
- **Rozhodnutí:** V `remio-win` je vlastní tenké rozhraní v Rustu volané z C#, nad `yrs-bridge` a `cal-core`. `remio-core` se nemění.
- **Alternativy:** snížit UniFFI v `remio-core` na 0.32 kvůli `uniffi-bindgen-cs`; počkat na verzi nástroje pro 0.33.
- **Důsledky:** Rozhraní se udržuje ručně, sestavení aplikace potřebuje Rust.

### D-125 – Windows: přiřazování úkolů
- **Datum:** 2026-12-23
- **Stav:** Platné
- **Rozhodnutí:** Windows má přiřazování úkolů ve sdíleném seznamu jako Mac. Nejdřív se dokreslí do návrhu, po schválení se postaví.
- **Alternativy:** bez přiřazování.

### D-126 – Windows: stavba editoru poznámek
- **Datum:** 2026-12-23
- **Stav:** Platné
- **Rozhodnutí:** Každý řádek je vlastní textové pole (`RichEditBox`). Výběr přes více řádků a Zpět/Znovu řeší aplikace sama. Zpět vrací jen vlastní kroky a jen tam, kde obsah mezitím nepřepsal někdo jiný.
- **Alternativy:** jedno textové pole pro celou poznámku (tabulky, zaškrtávátka a obrázky v něm nejdou udělat); `UndoManager` z Yrs (vyžadoval by zásah do `remio-core`, viz D-124).
- **Důsledky:** Logika editoru je v `Remio.Core/Notes` a má testy. Úpravy tabulek jsou v místní nabídce buňky, v návrhu nakreslené nejsou.
