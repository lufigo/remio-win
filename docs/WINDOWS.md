# remio – Windows

Klient pro Windows: všechny funkce Mac aplikace, vzhled typický pro Windows 11. Stav: návrh obrazovek, kód zatím není.

Funkce a chování Macu, ze kterých se vychází, popisují [docs/APPLE.md](https://github.com/lufigo/remio/blob/main/docs/APPLE.md) a [docs/CALENDAR.md](https://github.com/lufigo/remio/blob/main/docs/CALENDAR.md) v hlavním repu. Texty v aplikaci se řídí Microsoft Writing Style Guide (velká písmena jen na začátku, krátké popisky).

Rozhodnutí o Windows se zapisují sem s číslem z řady hlavního repa (`D-xxx`).

## Návrh

Obrazovky jsou v [design/](../design/README.md). Styl majitel schválil 2026-12-23. Zatím nenakreslené: import a export, přesun a šablony poznámek, zmínky a komentáře v detailu, veřejný odkaz poznámky, nastavení kalendáře a jeho zdroje, editor typu schůzky, Najít čas, tmavé varianty kromě Úkolů.

## Otevřené

- Ověřit, že Win+Alt+R nepoužívá systém.
- Lokální databáze a knihovny pro HLC, UUIDv7 a fractional index v .NET (D-052).
- Napojení Rust jader z .NET.
- Podpisový certifikát a aktualizátor instalátoru.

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
