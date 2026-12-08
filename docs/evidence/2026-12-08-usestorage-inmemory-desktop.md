# UseStorage() resolved InMemoryKeyValueStorage on net10.0-desktop

Session 018xTsJPLj3gT3nuA3MNMbMZ, 2026-12-08. Uno.Sdk 7.0.22, Uno.Extensions.Storage 8.0.1, .NET 10.0.15, Windows 11 (Skia desktop).

## Symptom
`IRecordStore` wrote the inspection snapshot through `IKeyValueStorage.SetAsync` after every change. The header read ALL SAVED (the write returned without error). After `uno_app_restart` the queue showed C4-00917 as NOT STARTED: nothing had been restored.

`%LOCALAPPDATA%\Proof\com.companyname.proof\Settings\Local.dat` held Uno's own keys (CurrentTheme, HotDesign window size) and never the record key.

## Probe
A temporary trace in `RecordStore` (file in %TEMP%, removed before commit):

```
15:50:10.154 load Uno.Extensions.Storage.KeyValueStorage.InMemoryKeyValueStorage keys=[]
15:50:38.378 save ok keys=[proof.record.v1]
15:50:39.883 save start events=1
15:50:39.883 save ok keys=[proof.record.v1]
```

So the key exists within the process, in memory only. The docs (Storage overview, key-value table) say "Other (e.g. Skia Desktop): ApplicationData settings (unencrypted file)".

## Fix that held
Store one JSON file in `ApplicationData.Current.LocalFolder` (`CreateFileAsync` + `FileIO.ReadTextAsync` / `WriteTextAsync`, source-generated `RecordJson` context). After the change the app created `LocalState\record.v1.json` on launch (the load path). The save and relaunch round trip is pending a runtime pass.
