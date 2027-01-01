# Asset-guide: Nomad → Blender → Unity

Så här gör du en modell som ersätter en platshållare i spelet. Allt som ska modelleras står i
[`Assets/_Game/Data/content.csv`](../Assets/_Game/Data/content.csv), en rad per modell. Spelet fungerar
redan med platshållare, så du kan byta ut dem en i taget i vilken ordning du vill.

## Kort version

1. **Nomad:** skulptera formen.
2. **Blender:** importera, förenkla till mobilbudget, UV-packa, måla texturen, sätt pivot.
3. **Exportera** `SM_<Namn>.fbx` + `T_<Namn>.png` till `Assets/_Game/Art/Incoming/`.
4. **Unity** byter platshållaren mot din modell automatiskt. Tryck Play.

## Namn: det enda som måste stämma

Id i `content.csv` → filnamn i TitleCase:

| id i content.csv | Modell | Textur |
| --- | --- | --- |
| `house_classic` | `SM_House_Classic.fbx` | `T_House_Classic.png` |
| `shop_flower` | `SM_Shop_Flower.fbx` | `T_Shop_Flower.png` |
| `play_swing_set` | `SM_Play_Swing_Set.fbx` | `T_Play_Swing_Set.png` |
| `decor_bench_wood` | `SM_Decor_Bench_Wood.fbx` | `T_Decor_Bench_Wood.png` |

Stämmer namnet hamnar modellen på samma prefab som platshållaren, och allt i spelet (butiken, startgatan,
sparfiler) pekar automatiskt på den nya modellen.

## Varianter (barnobjekt i Blender)

Varje variant är ett eget objekt på toppnivå i Blender-filen, med exakt detta namn:

| Typ | Varianter |
| --- | --- |
| Hus (`house_*`) | `Phase0_Decayed`, `Phase1_Repaired`, `Phase2_Painted`, `Phase3_Decorated`, `Scaffold` |
| Affärer och kvartersbyggnader (`shop_*`, `community_*`, `play_*`) | själva byggnaden + `Scaffold` |
| Blommor, träd, buskar | `Stage0_Sprout`, `Stage1_Growing`, `Stage2_Bloom` |
| Allt annat | inga varianter behövs |

`Scaffold` (byggnadsställning) visas medan något byggs eller renoveras. Spelet visar en variant i taget.

**Tips för husen:** Modellera `Phase3_Decorated` först (den finaste). Duplicera den och ta bort
blomlådor och dekor → `Phase2_Painted`. Gör väggarna enfärgade/oputsade → `Phase1_Repaired`.
Lägg till brädor för fönstren, trasiga takpannor och en sned planka → `Phase0_Decayed`.
Spelet gör dessutom `Phase0` grå automatiskt, så den behöver inte målas grå.

## Vilken fil innehåller vad?

| Fil | Innehåll |
| --- | --- |
| `SM_<Namn>.fbx` | Formen: punkter, ytor och UV-kartan (som säger var på bilden varje yta hämtar sin färg) |
| `T_<Namn>.png` | Färgen: bilden som läggs på formen |
| `T_<Namn>_Mask.png` | Vilka ytor som får målas om (bara hus) |
| `SM_<Namn>_Anim.fbx` | Skelett och rörelser (bara sådant som ska animeras) |

UV-kartan är som ett utvikt presentpapper: Blender vecklar ut modellen platt, du målar på det platta papperet,
och spelet viker ihop det runt modellen igen. Texturen och masken använder samma UV-karta, så de passar alltid ihop.

Använd FBX, inte OBJ: OBJ kan inte spara animationer. SVG är platta teckningar och används inte till modeller.

## Steg för steg

### 1. Nomad Sculpt
- Skulptera i högupplösning. Lägg detaljer som syns från ovan: takpannor, fönsterkarmar, plankor.
- Överdriv formerna något (större fönster, tjockare tak). Spelet ses ovanifrån på avstånd, så små detaljer försvinner.
- Exportera som `.glb` (eller `.obj`) till `ArtSource/nomad/`.

### 2. Blender: form och storlek
- **Skala:** 1 enhet = 1 meter. En cell i spelet är 0,5 m. Fotavtrycket (`w` × `h` i content.csv) är i celler,
  så `w=10, h=10` betyder 5 × 5 m. Håll modellen inom det.
- **Pivot:** mitt på fotavtrycket, nere vid marken (z = 0). *Object → Set Origin*, och flytta objektet så att origo hamnar rätt.
- **Riktning:** framsidan (dörren) mot **−Y** i Blender. Kameran tittar snett uppifrån, från samma håll.
- **Förenkla till mobilbudget:** lägg *Decimate*-modifier på Nomad-modellen eller gör en enkel retopo.
  Budget per variant (trianglar):

  | Typ | Max trianglar |
  | --- | --- |
  | Hus, butik | 6 000 |
  | Träd, damm | 1 500 |
  | Dekor | 800 |
  | Buske/häck | 500 |
  | Staket | 300 |
  | Blomma, gröda | 200 |

  Importen varnar i Unitys Console om du går över.

### 3. Blender: färg (textur)
- **UV:** *Smart UV Project* eller egen UV, packad i **en** textur per modell.
- **Måla:** *Texture Paint* direkt på den förenklade modellen, eller måla i högupplösning och baka
  (*Bake → Diffuse/Color*) från Nomad-modellen till den förenklade. Baka gärna in mjuka skuggor (AO) i färgen, det ger Township-känslan.
- **Storlek:** 1024 × 1024 räcker för hus, 512 för dekor, 256 för små växter. Unity begränsar ändå till 1024.
- Alla varianter (Phase0–3, Scaffold) kan dela samma textur. Lägg dem bredvid varandra i UV:n.
- **Ett material** per modell.

### 3b. Färgbyte: gör väggarna målbara (bara hus)
Spelaren ska kunna byta fasadfärg. Du gör **en** modell; spelet lägger på färgen. Då behöver spelet veta vilka ytor som får färgas:

1. Måla klart den vanliga texturen `T_House_Classic.png`. Gör väggarna ljusa (nästan vita med mjuka skuggor), så blir färgerna rena.
2. Skapa en ny bild i Blender, lika stor, helt **svart**. Döp den till `T_House_Classic_Mask.png`.
3. Måla **vitt** på väggarna i *Texture Paint*. Tak, fönster, dörrar och knutar ska förbli svarta.
4. Lägg masken i `Art/Incoming` tillsammans med modellen och texturen.

Färgerna som går att välja står i `Assets/_Game/Data/facades.csv`: en rad per färg, med hus, nivå och pris.
Utan mask fungerar huset ändå, men då går det inte att måla om.

### 4. Exportera
- *File → Export → FBX*:
  - *Limit to: Selected Objects* (markera alla varianter)
  - *Apply Scalings: FBX All*, *Forward: −Z Forward*, *Up: Y Up*
  - *Geometry → Vertex Colors: None* (färgen ligger i texturen)
  - Ingen animation
- Spara till `Assets/_Game/Art/Incoming/SM_<Namn>.fbx`.
- Spara texturen till `Assets/_Game/Art/Incoming/T_<Namn>.png`.
- Spara `.blend`-filen i `ArtSource/` (den ignoreras av Unity men sparas i git via LFS).

### 5. Unity
Byt till Unity. Importen sker av sig själv:
- Modellen flyttas till `Art/Models/<kategori>/` och texturen till `Art/Textures/Models/`.
- Prefaben `PF_<Namn>` byggs om med din modell. Platshållaren försvinner.
- Ett material `M_<Namn>` skapas med din textur.
- Fotavtrycket räknas från modellens storlek.

Kontrollera Console efter gula varningar (budget, pivot, material). Tryck Play.

Ny version av samma modell? Lägg den i `Incoming` med samma namn igen. Allt uppdateras, inget går sönder.

## Ändra pris, tider, nivåer

Allt speldata står i CSV-filerna i `Assets/_Game/Data/`. Öppna dem i Excel/Numbers/Google Sheets,
spara som CSV och kör **NG → Content → Import All** i Unity.

| Fil | Innehåll |
| --- | --- |
| `content.csv` | Allt som kan placeras: pris, byggtid, XP, nivå, fotavtryck, växttid, skörd |
| `facades.csv` | Husens fasader/färgvarianter per nivå |
| `neighbors.csv`, `quests.csv` | Grannarna och deras uppdrag (tutorialen är de första) |
| `resources.csv` | Varor: pris och från vilken nivå de dyker upp i beställningar |
| `recipes.csv` | Recept i affären och trädgårdsbutiken |
| `levels.csv` | XP per nivå och belöningar (`python Tools/balance/generate_levels.py 30`) |
| `start_layout.csv` | Den nedgångna startgatan (`python Tools/content/generate_start_layout.py`) |
| `expansions.csv` | Områden som låses upp med nivå + mynt |

Fler nivåer = fler rader i `levels.csv` och högre `unlock` på nytt innehåll. Ingen kod behövs.

## Prestanda: så flyter det på svaga telefoner

Spelet väljer själv grafiknivå vid start (`Scripts/Game/DeviceTier.cs`):

| Nivå | Vilka enheter | Inställningar |
| --- | --- | --- |
| Low | < 3,5 GB RAM eller ≤ 4 kärnor | 85 % upplösning, ingen kantutjämning, enkla skuggor, ingen post-processing, 30 fps |
| Medium | Vanliga telefoner | Full upplösning, 2× kantutjämning, 30 fps |
| High | Nya telefoner, surfplattor, dator | 4× kantutjämning, HDR, bättre skuggor, 60 fps |

Det som spelar störst roll och som du styr som modellerare:
1. **Håll triangelbudgeten.** Trianglar per variant, inte summan. Bara en variant syns åt gången.
2. **Små texturer.** 1024 för hus, mindre för allt annat. Unity komprimerar dem automatiskt (ASTC/ETC2 på mobil).
3. **Ett material per modell.** Varje extra material kostar ett extra ritanrop.
4. **Inga separata småobjekt.** Slå ihop fönster, dörrar och detaljer till samma mesh per variant (*Ctrl+J*).
5. **Inga genomskinliga ytor** om det inte behövs (glas kan vara en ljusblå, ogenomskinlig färg).

Mät på riktigt: Debug-knappen i spelet visar FPS och vilken grafiknivå som valts.

## Egna bilder till renoveringen

Smutsen, brädorna, svampen, hammaren och rollern ritas just nu av koden. Lägg en egen kvadratisk PNG med genomskinlig
bakgrund (256 × 256) i `Assets/_Game/Resources/Work/` så används den i stället. Skapa mappen om den saknas. Namn:

`T_Work_Dirt`, `T_Work_Plank`, `T_Work_Nail`, `T_Work_Paint`, `T_Work_Ring`, `T_Work_Flower`, `T_Work_Sponge`, `T_Work_Hammer`, `T_Work_Roller`

`T_Work_Paint` och `T_Work_Flower` ska vara vita/ljusa, eftersom spelet färgar dem. I `T_Work_Roller` blir det vita målarfärg.

## Rörelse och "reaktioner"

Du behöver inte animera i Blender för det mesta. Spelet sköter det i kod:

| Det här | Görs av spelet automatiskt |
| --- | --- |
| Studs när man trycker på något | Ja (squash and stretch) |
| Poppar upp när något placeras | Ja |
| Snurrar bort med damm/vattenstänk när ogräs rensas | Ja |
| Färgvåg + glitter när ett hus blir klart | Ja |
| Träd, buskar och blommor vajar i vinden | Ja |

**Rörliga delar:** döp en del (ett objekt i Blender) med ett prefix, så rör den sig i spelet:

| Prefix | Rörelse | Exempel | Var origo ska sitta |
| --- | --- | --- | --- |
| `Swing_` | Pendlar fram och tillbaka | gungsäte, hängande skylt, grind | i upphängningen/gångjärnet |
| `Spin_` | Snurrar runt uppåtaxeln | väderflöjel, fontänens skål | i mitten |
| `Bob_` | Guppar upp och ner | fågel, näckros | var som helst |
| `Sway_` | Vajar svagt | flagga, tvättlina, hög blomma | där den sitter fast |

Exempel: gungställningen har ett objekt `Swing_Seat` (rep + säte) med origo uppe i bommen.

**Ändra studsen:** den finns i `Assets/_Game/Scripts/World/PlaceableView.cs`.
- `Bounce(float strength = 0.12f)`: hur mycket objektet trycks ihop. Prova 0.2 för mer, 0.06 för mindre.
- `0.35f` i `BounceRoutine`: hur många sekunder studsen tar.

Vill du animera studsen själv i Blender, sätt nyckelbilder på skalan (*I → Scale*) med origo vid marken:

| Bild (30 fps) | Höjd (Z) | Bredd (X, Y) |
| --- | --- | --- |
| 1 | 1,00 | 1,00 |
| 4 | 0,88 | 1,08 |
| 8 | 1,07 | 0,95 |
| 11 | 1,00 | 1,00 |

När det blir bredare ska det bli lägre, och tvärtom. Det är det som ger den mjuka känslan.

**Riktiga animationer** (grannarna som går, en dörr som öppnas, en hund som viftar på svansen) görs i Blender:
1. Rigga med *Rigify* (människor) eller några enkla ben (djur, dörrar).
2. Animera i *Action Editor*. Ett klipp per rörelse: `Idle`, `Walk`, `Wave`, `Happy`.
3. Döp filen med `_Anim`, t.ex. `SM_Neighbor_Nora_Anim.fbx`, och exportera med *Bake Animation* påslaget.
4. Säg till, så kopplar jag in klippen så att grannarna vinkar när ett uppdrag blir klart, och liknande.

För människofigurer går det också att använda färdiga gratisanimationer från Mixamo på en egen modell.
