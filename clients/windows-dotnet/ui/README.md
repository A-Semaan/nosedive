# Nosedive interface

The Windows app's window is this React app, shown in WebView2 by `Nosedive.Windows`
(`Views/MainWindow.xaml.cs`). It talks to the app only through WebView2 messages
(`src/host.ts` ↔ `Ui/WebBridge.cs` and `Ui/UiApi.cs`); it has no network access.

The built files in `../src/Nosedive.Windows/UiDist` are committed and embedded in the exe, so
building the app needs no Node.js. After changing anything here, rebuild them:

```
cd clients/windows-dotnet/ui
npm ci
npm run build
```

`npm run dev` opens the interface in a browser with a demo stand-in for the app
(`src/demoHost.ts`). Add `?screen=wizard` for the first-run setup or `?screen=busy` for a
conversation in progress.

Safety stays native: leaving dry run, every send/delete/buy/pay confirmation and the Esc-twice
stop are WPF windows and hooks, never web pages.
