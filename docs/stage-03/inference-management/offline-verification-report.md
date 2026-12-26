# Disconnected verification

**Pending.** The live checks used a cloud-disabled Ollama process on loopback while Windows stayed online. The development session was not disconnected and Windows firewall and adapter settings were not changed.

Use an interactive session where network isolation will not interrupt access. Use a disposable Windows application profile or account, and an existing local model. Exit the Ollama instance you intend to test, leaving unrelated clients alone. Disconnect Ethernet and Wi-Fi and exit VPNs or other uplinks. Confirm that no external IPv4 or IPv6 default routes remain. Keep loopback intact.

In a PowerShell window, start the test server:

```powershell
$env:OLLAMA_HOST = '127.0.0.1:11435'
$env:OLLAMA_NO_CLOUD = '1'
ollama serve
```

Verify that the startup log reports cloud disabled true and that the listener on port 11435 is loopback-only. If models are in an authorized custom store, point OLLAMA_MODELS at that store before starting. In a second window:

```powershell
$env:Ollama__BaseAddress = 'http://127.0.0.1:11435'
dotnet run --project Arvi.Desktop -c Release --no-build
```

1. Open Settings > AI Models, refresh the local inventory, save a model profile, create a prompt and attach it to the profile. Change queue capacity and save it.
2. Open Chat, load the model, stream a reply, then ask a follow-up using the previous turn. Use a smaller context for a long exchange and verify older history stays in the transcript. Check that an oversized input is rejected with its text intact.
3. Stop a generating reply, then send a new request. Confirm the stopped reply was not saved as complete. Close and reopen Arvi and verify the earlier exchanges and model, prompt, and queue settings persist.
4. With the test model unloaded, run the opt-in tests below. These exercise FIFO admission, queued/active cancellation, streaming, repeated inference, and model residency. They use cached models and do not download weights.
5. Stop only the dedicated server and check that Chat eventually reports it unavailable. Restart it, verify the health and Send controls recover, then shut down Arvi and the test runtime. Reconnect external networking after recording the outcome.

```powershell
$env:ARVI_OLLAMA_LIVE = '1'
$env:ARVI_OLLAMA_URL = 'http://127.0.0.1:11435'
dotnet test tests/Arvi.AI.Tests -c Release --no-build --filter TestCategory=LiveOllama
```

Perform builds and package restore before disconnecting.
