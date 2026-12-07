# Changelog

## 1.1.0 (w przygotowaniu)

### Naprawione
- Czas na potwierdzenie zmian liczy się od zakończenia ich stosowania, a nie od początku.
- Nie można już „potwierdzić” zmian, które zostały cofnięte.
- Nieudany powrót lub niedokończone wycofanie są ponawiane automatycznie; okno pokazuje ten stan.
- Błąd na początku włączania nie zostawia fałszywego statusu „Blokada: WŁĄCZONA”.
- Ponowne „Zastosuj” w trakcie oczekiwania nie nadpisuje ostatniej potwierdzonej konfiguracji.
- Brak karty sieciowej nie blokuje wycofania (ostrzeżenie w logu).
- Wycofanie próbuje przywrócić oryginalny typ wartości `LogFilePath` w profilach zapory
  (jeszcze niepotwierdzone testem na czystym systemie).
