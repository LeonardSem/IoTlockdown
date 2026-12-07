# Changelog

## 1.1.0 (w przygotowaniu)

### Dodane
- Eksport i import ustawień do pliku; hasło tylko na życzenie. Przy imporcie brakujące programy można
  wskazać w nowej lokalizacji albo pominąć.
- Przycisk „Wyłącz tylko aktualizacje” / „Przywróć aktualizacje”, działający bez zmian w zaporze.
- Przy włączaniu i stosowaniu zmian wybór: Windows Update wyłączone albo dozwolone (svchost, TCP 80/443).
- Przy wycofywaniu wybór: przywrócić wszystko albo zostawić aktualizacje wyłączone i pilnowane przez strażnika;
  przycisk „Przywróć aktualizacje”.
- Ostrzeżenie w oknie i logu, gdy zasady grupy lub zapora innej firmy osłabiają blokadę.

### Zmienione
- Do białej listy można dodać tylko pliki `.exe`; `svchost.exe` jest zablokowany, także we wpisach z wersji 1.0.
- Ostrzeżenie przy regule adresu otwierającej porty 80/443 do internetu wszystkim programom.
- Dokładniejsza walidacja adresów i nazw.
- Strażnik przywraca także zasady Windows Update w rejestrze, wyłączone IPv6 i usługę `WaaSMedicSvc`.
- Błąd jednego kroku strażnika nie zatrzymuje pozostałych.
- Strażnik zapisuje w logu, że zapora była wyłączona lub nie blokowała, zanim ją przywróci.
- Konfiguracja jest zapisywana atomowo; uszkodzoną zastępuje ostatnia dobra kopia.

### Naprawione
- Czas na potwierdzenie zmian liczy się od zakończenia ich stosowania, a nie od początku.
- Nie można już „potwierdzić” zmian, które zostały cofnięte.
- Nieudany powrót lub niedokończone wycofanie są ponawiane automatycznie; okno pokazuje ten stan.
- Błąd na początku włączania nie zostawia fałszywego statusu „Blokada: WŁĄCZONA”.
- Ponowne „Zastosuj” w trakcie oczekiwania nie nadpisuje ostatniej potwierdzonej konfiguracji.
- Brak karty sieciowej nie blokuje wycofania (ostrzeżenie w logu).
- Wycofanie próbuje przywrócić oryginalny typ wartości `LogFilePath` w profilach zapory
  (jeszcze niepotwierdzone testem na czystym systemie).
