# Popisky příčných řezů – Civil 3D 2026 a 2027

Plugin pro **Civil 3D 2026 a 2027**. Příkazem `PR_POPISKY` popíše všechny příčné řezy železničního koridoru:

- sklony svahů (1:1.25, 1:1.5, 1:2.5, 1:2 …),
- sklon zemní pláně se šipkou (skutečná hodnota z koridoru),
- šířkové kóty od osy koleje (1700 / 3000),
- výškové kóty (`TK` v ose, hrana lože, hrana pláně, dno příkopu).

Popisky se navzájem nepřekrývají. Příkaz `PR_SMAZAT` je zase smaže.

Návod krok za krokem a ZIP ke stažení: **https://mandys-tobias-koc.vercel.app**

## Instalace

1. Stáhni `PopiskyRezu_Civil3D.zip` a rozbal ho.
2. Zavři Civil 3D a spusť `1_NAINSTALOVAT.bat`.
3. Spusť Civil 3D, u okna zabezpečení klikni na **Vždy načíst**.
4. Otevři **kopii** výkresu a napiš `PR_POPISKY`.

## Požadavky

- Civil 3D 2027 (.NET 10) nebo Civil 3D 2026 (.NET 8). Balíček obsahuje obě verze, Civil si načte tu svoji. Starší verze nejsou podporované.
- Koridor z podsestav `RailSingleTrackCANT_w_ExtraLayers` a `BasicSideSlopeCutDitch`.
- Vzorkovací čáry a zobrazení příčných řezů.

Plugin v sadách stylů kódů odebere popisky sklonů u spojů, které kreslí sám
(`Ballast`, `Subballast`, `Daylight`, `Daylight_Cut`, `Daylight_Fill`, `Slope_Link`), aby nebyly dvakrát.

## Struktura

| Složka / soubor | Obsah |
|---|---|
| `index.html` | Úvodní stránka webu |
| `popisky-rezu/index.html` | Návod k pluginu |
| `zkraceni-kolejnic/` | Grafické zkrácení kolejnic: návod a skript `zkraceni.lsp` ([repo](https://github.com/mandystobias-commits/zkraceni-kolejnic)) |
| `PopiskyRezu_Civil3D.zip` | Hotový balíček ke stažení |
| `balicek/` | Obsah ZIPu (plugin + instalační skripty) |
| `src/` | Zdrojový kód (C#) |

## Sestavení

```bash
dotnet build src/PopiskyRezu.csproj -c Release        # Civil 3D 2027
dotnet build src/2026/PopiskyRezu.csproj -c Release   # Civil 3D 2026
```

Projekty odkazují na knihovny z `C:\Program Files\Autodesk\AutoCAD 2027` a `AutoCAD 2026`.

## Autor

Mandys Tobias, KOC. Licence MIT.
