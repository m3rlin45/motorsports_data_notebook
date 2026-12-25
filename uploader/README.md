# Inferno Uploader

The standalone Windows app monitors a dedicated RaceStudio folder. Link it from the Team page for its build environment. An unscoped owner, admin or engineer names and approves the uploader with a passkey. If the browser did not receive the pairing code, copy it from the app and paste it on the Team page. Confirm the destination team in Windows before choosing a dedicated folder. The app encrypts the device secret for the current Windows user. Revoking the uploader on the Team page ends server access. Forgetting it locally removes this computer's saved link.

Choose a team-specific folder and confirm whether to include existing files. When linking again to the same team, the app offers to resume the previous queue, including its folder, exclusions and upload history. Startup at login is opt-in for the current Windows user. Source files stay in place. Automatic software updates are deferred to #441.

## Downloading the uploader

On the [Build Inferno Uploader workflow](https://github.com/m3rlin45/motorsports_data_notebook/actions/workflows/build-uploader.yml), open a completed PR or master run and download the `InfernoUploader-Staging` artifact. Unzip it and run `InfernoUploader-Staging.exe`. The unsigned executable may trigger a Windows security warning. Use it for testing. Staging data can be wiped at any time. After a wipe, select **Reset upload history…** to recheck the confirmed team's folder, preserving the exclusions you chose when linking the folder.

Each release from v1.7.0 on provides the production build, `InfernoUploader.exe`, on the [GitHub releases page](https://github.com/m3rlin45/motorsports_data_notebook/releases). It is not signed yet, so Windows may warn before the first run. Each build connects to its own environment and maintains a separate local queue, device credential, single-instance lock and Windows login startup entry.

## Upload behavior

Every 30 seconds the queue looks for XRK and XRZ files. It waits for unchanged file metadata across two observations at least two seconds apart and opens the file against concurrent writers while allowing readers during hashing and uploading. A local state file tracks pending versions, retries and the content hashes of completed, excluded and server-skipped files, so renamed copies remain suppressed. A file purged by the team is skipped without transferring it or retrying automatically. Future-only folder selection requires the existing recordings to be readable and unchanged while their hashes are saved. It never stores upload URLs. When a transfer stops, the next attempt requests a reservation again and probes storage for the next byte. Quota failures remain pending and retry after 30 minutes. Other rejected files require an explicit retry or a new file version. A revoked link pauses the queue.

From the checkout root on a machine with the repository .NET SDK, run the offline tests and build a self-contained x64 Windows executable.

```sh
dotnet test uploader/Queue.Tests
dotnet test uploader/Transport.Tests
dotnet publish uploader/Windows -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
```

The default build is staging. To test or publish the production variant, add `-p:UploaderEnvironment=Production` to the commands. On Windows, run `dotnet test uploader/Windows.Tests` for protected credential storage tests as well.

## Storage Testbench

Run this optional integration check from the checkout root on Linux with PostgreSQL 18, uv, curl and the .NET SDK. Start `uploader/Testbench/start.sh` in one terminal. It fetches a pinned [Storage Testbench](https://github.com/googleapis/storage-testbench) archive, verifies the download and serves the in-memory store on loopback. Run `uploader/Testbench/run.sh` in another terminal, then stop Testbench with Ctrl+C. Use an isolated checkout with no other local cloud test database running.

The check imports the repository sample XRZ, goes offline, reopens the queue and loses the response to the first 8 MiB chunk. It checks resumption, the PostgreSQL catalog, object bytes and preservation of the source. The local transport substitutes a metadata token and maps storage authority and origin to loopback. The test signs in with a software passkey, approves the device, uploads with a device credential, checks the result in the browser catalog and revokes the device. Verify live IAM, CORS and logging separately in staging.
