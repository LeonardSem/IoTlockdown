# IotLockdown

Narzędzie dla Windows, które **odcina komputer od internetu** za pomocą Zapory Windows i przepuszcza tylko ruch, na który wyraźnie pozwolisz.

Przydaje się na komputerach, które mają działać „po cichu” — np. sterujących urządzeniami IoT, kioskach czy stanowiskach, które nie powinny same się aktualizować ani łączyć z nieznanymi serwerami.

## Co robi

- **Biała lista programów** — wybierasz programy, które mogą łączyć się z siecią (z internetem i siecią lokalną, tylko z siecią lokalną albo tylko z podanymi adresami).
- **Biała lista adresów** — możesz zezwolić na połączenia z konkretnymi adresami IP i portami.
- **Blokuje wszystko inne** — pozostałe reguły zapory są wyłączane, a ruch spoza listy odrzucany.
- **Wyłącza Windows Update i IPv6**, żeby system nie omijał blokady.
- **Pilnuje blokady w tle** — zadanie w Harmonogramie zadań regularnie przywraca reguły, gdyby ktoś je zmienił.
- **Zabezpieczenie przed odcięciem się** — po zastosowaniu zmian trzeba je potwierdzić w ciągu 60 sekund; bez potwierdzenia program sam przywraca poprzedni stan.
- **Podgląd zablokowanych połączeń** — pokazuje, które programy próbowały się połączyć i zostały zatrzymane.
- **Opcjonalne hasło** do otwierania programu.
- **Pełne wycofanie** — jednym przyciskiem przywraca zaporę, Windows Update, usługi i IPv6 do stanu sprzed blokady.

## Wymagania

- Windows 10 lub 11 (64-bit)
- Uprawnienia administratora

## Jak używać

1. Pobierz `IotLockdown.exe` z zakładki **Releases** (po prawej stronie repozytorium).
2. Uruchom jako administrator.
3. Dodaj programy i adresy, które mają mieć dostęp do sieci.
4. Kliknij **Włącz blokadę** i potwierdź zmiany w ciągu 60 sekund.

Aby wszystko cofnąć, otwórz program i kliknij **Wycofaj blokadę**, a potem uruchom komputer ponownie.

## Budowanie ze źródeł

Wymaga [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0). W PowerShell, w folderze repozytorium:

```powershell
.\build.ps1
```

Gotowy plik pojawi się w `publish\IotLockdown.exe` (działa bez instalowania .NET).

## Uwaga

Program zmienia ustawienia zapory i systemu. Przed użyciem na ważnym komputerze przetestuj go na maszynie testowej, zwłaszcza jeśli łączysz się z nim zdalnie — upewnij się, że program do zdalnego dostępu jest na białej liście.
