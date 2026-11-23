# Pdm.AddIn

The .NET Framework 4.8 COM add-in with the 6147 task pane.

- `PdmAddin.cs`: what SOLIDWORKS loads; task pane, theme, FeatureManager right-click items, events.
- `PdmApp.cs`: the pane's state and actions; live updates, the "Check out?" question, the outside-the-vault warning.
- `SwHost.cs`: `ICadHost` with SOLIDWORKS (references, properties, save, previews, reload).
- `DocWatch.cs`: events per open document.
- `Ui/`: `Theme.xaml`, `Pane.xaml`, `Theme.cs` (tokens), `PdmPane.cs`, `TreeModel.cs`, `Ask.cs`.
- `Icons/`: Lucide icons made by `make-icons.mjs` from the portal's pinned lucide-react.
