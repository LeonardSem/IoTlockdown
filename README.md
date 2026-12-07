# IotLockdown

Narzędzie dla Windows, które **odcina komputer od internetu** za pomocą Zapory Windows i przepuszcza tylko ruch, na który wyraźnie pozwolisz.

Przydaje się na komputerach, które mają działać „po cichu” — np. sterujących urządzeniami IoT, kioskach czy stanowiskach, które nie powinny same się aktualizować ani łączyć z nieznanymi serwerami.

## Co robi

- **Biała lista programów** (tylko pliki `.exe`): internet i sieć lokalna, tylko sieć lokalna albo podane adresy.
- **Biała lista adresów**: konkretne adresy IP i porty, dla wszystkich programów.
- **Blokuje wszystko inne**: pozostałe reguły zapory są wyłączane, a ruch spoza listy odrzucany.
- **Wyłącza IPv6**, a Windows Update wyłącza lub przepuszcza, zależnie od Twojego wyboru.
- **Potwierdzenie zmian**: bez potwierdzenia w ciągu 60 sekund program przywraca poprzedni stan.
- **Strażnik** przy starcie systemu i co 5 minut naprawia zmiany w blokadzie.
- **Eksport i import ustawień** do powielania na wielu komputerach.
- **Podgląd zablokowanych połączeń** i opcjonalne hasło do programu.
- **Wycofanie** zapory, IPv6 i ustawień aktualizacji do stanu sprzed blokady.

## Wymagania

- Windows 10 lub 11 (64-bit)
- Uprawnienia administratora

## Jak używać

1. Pobierz `IotLockdown.exe` z zakładki **Releases** albo zbuduj ze źródeł.
2. Uruchom jako administrator.
3. Dodaj programy i adresy, które mają mieć dostęp do sieci. Program do zdalnego dostępu dodaj koniecznie.
4. Kliknij **Włącz blokadę**, wybierz ustawienie aktualizacji i potwierdź zmiany w ciągu 60 sekund.

Po każdej zmianie listy kliknij **Zastosuj zmiany**.

## Windows Update

| Wybór | Działanie |
|---|---|
| Wyłącz aktualizacje (domyślnie) | zasady w rejestrze, wyłączone usługi, brak ruchu w zaporze |
| Zostaw włączone | przywrócone ustawienia sprzed blokady i reguła dla `svchost.exe`, TCP 80/443 |

„Zostaw włączone” otwiera te porty także innym usługom Windows uruchamianym przez `svchost.exe`.

Przycisk **Wyłącz tylko aktualizacje** wyłącza je bez zmian w zaporze. Przywracasz je przyciskiem
**Przywróć aktualizacje**.

## Wycofanie

Przycisk **Wycofaj blokadę** daje wybór:
- **zapora i IPv6**, aktualizacje zostają wyłączone i pilnowane (domyślnie),
- **wszystko**, także aktualizacje.

Po wycofaniu uruchom komputer ponownie. Nieudane wycofanie jest ponawiane automatycznie, a okno pokazuje
„Wycofywanie NIEDOKOŃCZONE”.

Brak potwierdzenia przy **pierwszym** włączeniu przywraca cały stan sprzed blokady, łącznie z aktualizacjami.

## Eksport i import

**Eksportuj ustawienia** zapisuje listę i ustawienia do pliku JSON. Hasło (w postaci skrótu) jest dołączane
tylko na życzenie. Przy **imporcie** lista jest zastępowana, a dla programów, których nie ma pod zapisaną
ścieżką, wskazujesz nową lokalizację albo je pomijasz. Zapora zmienia się dopiero po „Zastosuj”;
hasło z pliku obowiązuje od razu.

## Skrypty i nasłuchiwanie w sieci

- Reguły nie można przypisać do `.bat`, `.ps1` ani skrótu. Dodaj `.exe`, które skrypt uruchamia
  (np. `curl.exe`); taki program ma wtedy dostęp także poza tym skryptem.
- Dla `ping` włącz w **Ustawieniach** opcję „Zezwól na ping”.
- `svchost.exe` nie można dodać do listy.
- Dla programu nasłuchującego (np. HTTP lub OSC) można dodać regułę adresu z opcją połączeń przychodzących,
  podając adresy nadawców i port. Reguła otwiera też ruch wychodzący na ten port pod te adresy.

## Pliki i ślady w systemie

Konfiguracja, kopie stanu, log (`iot-lockdown.log`) i kopia programu dla strażnika są w
`C:\Program Files\IOT-Lockdown`. Program tworzy zadania `IOT-Lockdown-Guard` i `IOT-Lockdown-Revert`
w Harmonogramie zadań. Po wycofaniu folder z konfiguracją i logiem zostaje.

## Aktualizacja z wersji 1.0

Uruchom nowy `IotLockdown.exe`, kliknij **Zastosuj zmiany** i potwierdź. Dopiero wtedy strażnik używa
nowej wersji. Szczegóły w [CHANGELOG.md](CHANGELOG.md).

## Ograniczenia

- Między przebiegami strażnika zmiana w systemie może działać do 5 minut.
- Zasad grupy i zapór innych firm program nie zmienia, tylko ostrzega.
- Hasło chroni okno programu, nie zabezpiecza przed administratorem Windows.

## Budowanie ze źródeł

Wymaga [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0). W PowerShell, w folderze repozytorium:

```powershell
dotnet test
.\build.ps1
```

Gotowy plik pojawi się w `publish\IotLockdown.exe` (działa bez instalowania .NET).

`IotLockdown.exe --dry-run` wypisuje reguły, które powstałyby z konfiguracji, niczego nie zmieniając.

## Uwaga

Program zmienia ustawienia zapory i systemu. Przed użyciem na ważnym komputerze przetestuj go na maszynie
testowej, zwłaszcza jeśli łączysz się z nim zdalnie.
