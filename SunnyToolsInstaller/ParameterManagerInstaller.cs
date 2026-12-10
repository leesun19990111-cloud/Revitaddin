using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Xml.Linq;
using SunnyParameterManager.Core;

internal static class ParameterManagerInstaller
{
    internal static int Run()
    {
        Console.WriteLine("=== Sunny 매개변수 관리자 0.9.18 · Revit 2026 연결 모듈 설치 ===");
        Console.WriteLine("기존 Sunny Tools 애드인은 변경하지 않습니다.");
        using var installGate = new Mutex(false, @"Local\SunnyParameterManagerStandaloneInstaller");
        bool acquired = false;
        try
        {
            try { acquired = installGate.WaitOne(0); }
            catch (AbandonedMutexException) { acquired = true; }
            if (!acquired) throw new InvalidOperationException("다른 매개변수 관리자 설치가 진행 중입니다.");
            if (Process.GetProcessesByName("Revit").Length > 0 || Process.GetProcessesByName("SunnyParameterManager").Length > 0)
                throw new InvalidOperationException("Revit과 매개변수 관리자를 모두 저장·종료한 뒤 설치하세요. 실행 중인 프로그램은 강제 종료하지 않습니다.");
            var payload = Path.Combine(AppContext.BaseDirectory, "ParameterManager");
            var hashes = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(payload, "files.sha256.json"))) ?? throw new InvalidDataException("배포 검증 목록이 없습니다.");
            foreach (var required in new[] { "SunnyParameterManager.exe", "SunnyParameterManager.dll", "SunnyParameterManager.runtimeconfig.json", WorkerRegistration.CoreFile, "Bridge/" + WorkerRegistration.BridgeFile, "Bridge/" + WorkerRegistration.CoreFile })
                if (!hashes.ContainsKey(required)) throw new InvalidDataException("필수 파일이 없습니다: " + required);
            foreach (var pair in hashes)
            {
                var file = Path.GetFullPath(Path.Combine(payload, pair.Key));
                if (!file.StartsWith(Path.GetFullPath(payload) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("배포 경로 오류입니다.");
                using var stream = File.OpenRead(file);
                if (Convert.ToHexString(SHA256.HashData(stream)) != pair.Value) throw new InvalidDataException("배포 파일 검증 실패: " + pair.Key);
                if (Path.GetFileName(file).StartsWith("RevitAPI", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Autodesk API 파일은 배포하지 않습니다.");
            }
            var desktopRuntime = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "shared", "Microsoft.WindowsDesktop.App");
            if (!Directory.Exists(desktopRuntime) || !Directory.GetDirectories(desktopRuntime).Any(p => Path.GetFileName(p).StartsWith("8.")))
                throw new InvalidOperationException(".NET 8 데스크톱 런타임(x64)이 필요합니다. Microsoft 공식 런타임을 설치한 뒤 다시 실행하세요.");
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var target = Path.Combine(local, "SunnyTools", "ParameterManager", "App-0.9.18-" + DateTime.Now.ToString("yyyyMMddHHmmss") + "-" + Guid.NewGuid().ToString("N")[..6]);
            Directory.CreateDirectory(target);
            foreach (var pair in hashes)
            {
                var destination = Path.Combine(target, pair.Key);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(Path.Combine(payload, pair.Key), destination, false);
                using var stream = File.OpenRead(destination);
                if (Convert.ToHexString(SHA256.HashData(stream)) != pair.Value) throw new IOException("설치 파일 검증 실패: " + pair.Key);
            }
            var addins = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Autodesk", "Revit", "Addins", "2026");
            var bridgeDirectory = WorkerRegistration.BridgeDirectory(local);
            InstallWorker(addins, target, bridgeDirectory, hashes.Keys.Where(key => key.StartsWith("Bridge/", StringComparison.Ordinal)));
            var exe = Path.Combine(target, "SunnyParameterManager.exe");
            try
            {
                var shellType = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("바로가기 생성기를 찾을 수 없습니다.");
                dynamic shell = Activator.CreateInstance(shellType)!;
                var shortcutPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Sunny 매개변수 관리자.lnk");
                if (File.Exists(shortcutPath)) File.Copy(shortcutPath, Path.Combine(target, "PreviousShortcut.lnk"), false);
                dynamic shortcut = shell.CreateShortcut(shortcutPath); shortcut.TargetPath = exe; shortcut.WorkingDirectory = target; shortcut.Description = "여러 RVT 매개변수 조회·편집"; shortcut.Save();
            }
            catch (Exception ex) { Console.WriteLine("바로가기는 만들지 못했습니다: " + ex.Message); }
            Console.WriteLine("설치 완료: " + exe);
            Console.WriteLine("바탕화면의 'Sunny 매개변수 관리자'를 실행하세요.");
            Console.WriteLine("대상 RVT를 미리 열 필요는 없습니다. 프로그램의 'Revit 연결'이 별도 작업용 Revit을 시작합니다.");
            Console.WriteLine("독립형 연결 모듈의 등록 위치가 고정되었습니다. 처음 보안 확인이 표시되면 모듈 이름과 위치를 확인한 뒤 원하는 로드 옵션을 선택하세요.");
            Pause(); return 0;
        }
        catch (Exception ex) { Console.WriteLine("설치 중단: " + ex.Message); Pause(); return 1; }
        finally { if (acquired) installGate.ReleaseMutex(); }
    }
    internal static void InstallWorker(string addins, string target, string bridgeDirectory, IEnumerable<string> bridgeFiles)
    {
        var productFolder = Path.GetDirectoryName(Path.GetFullPath(target))!;
        var bridgePath = Path.GetFullPath(bridgeDirectory);
        if (!string.Equals(Path.GetDirectoryName(bridgePath), productFolder, StringComparison.OrdinalIgnoreCase) ||
            Directory.Exists(bridgePath) && File.GetAttributes(bridgePath).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidOperationException("고정 연결 모듈의 설치 위치를 확인하세요.");
        var stagedBridge = Path.Combine(target, "NextBridge");
        var previousBridge = Path.Combine(target, "PreviousBridge");
        Directory.CreateDirectory(stagedBridge);
        foreach (var relative in bridgeFiles)
            File.Copy(Path.Combine(target, relative), Path.Combine(stagedBridge, Path.GetFileName(relative)), overwrite: false);
        if (!File.Exists(Path.Combine(stagedBridge, WorkerRegistration.BridgeFile)) ||
            !File.Exists(Path.Combine(stagedBridge, WorkerRegistration.CoreFile)))
            throw new InvalidDataException("연결 모듈 설치 파일이 누락되었습니다.");

        bool backedUp = false, installed = false;
        try
        {
            if (Directory.Exists(bridgePath))
            {
                Directory.Move(bridgePath, previousBridge);
                backedUp = true;
            }
            Directory.Move(stagedBridge, bridgePath);
            installed = true;
            RegisterWorker(addins, target, Path.Combine(bridgePath, WorkerRegistration.BridgeFile));
        }
        catch
        {
            if (installed) Directory.Move(bridgePath, stagedBridge);
            if (backedUp) Directory.Move(previousBridge, bridgePath);
            throw;
        }
    }

    private static void RegisterWorker(string addins, string target, string assembly)
    {
        const string oldSunnyId = "09CCEBFA-3B16-45F2-8E64-4BFAE9D5315A";
        Directory.CreateDirectory(addins);
        var manifest = Path.Combine(addins, WorkerRegistration.ManifestName);
        var legacy = Path.Combine(addins, "SunnyParameterManager.addin");
        var legacyBackup = Path.Combine(target, "PreviousLegacyManifest.backup");
        var hasPrevious = File.Exists(manifest);
        if (hasPrevious)
        {
            if (!WorkerRegistration.IsOwned(XDocument.Load(manifest), WorkerRegistration.AddInId))
                throw new InvalidOperationException("독립형 연결 등록 파일을 다른 애드인이 사용 중입니다: " + manifest);
            File.Copy(manifest, Path.Combine(target, "PreviousManifest.backup"), false);
        }

        var xml = new XDocument(new XElement("RevitAddIns", new XElement("AddIn", new XAttribute("Type", "Application"),
            new XElement("Name", "SunnyParameterManager.Standalone"), new XElement("Assembly", assembly),
            new XElement("AddInId", WorkerRegistration.AddInId), new XElement("FullClassName", WorkerRegistration.EntryPoint),
            new XElement("VendorId", WorkerRegistration.VendorId), new XElement("VendorDescription", "Sunny 매개변수 관리자 전용 연결"))));
        // 이전 공용 이름은 독립형의 기존 ID가 확인되는 경우만 이관한다. Miya-X의 등록은 그대로 둔다.
        var staged = Path.Combine(addins, Guid.NewGuid().ToString("N") + ".tmp");
        bool legacyMoved = false;
        try
        {
            xml.Save(staged);
            if (IsLegacySunny(legacy, oldSunnyId))
            {
                File.Move(legacy, legacyBackup);
                legacyMoved = true;
            }
            File.Move(staged, manifest, overwrite: hasPrevious);
        }
        catch
        {
            if (legacyMoved) File.Move(legacyBackup, legacy);
            throw;
        }
        finally
        {
            if (File.Exists(staged)) File.Delete(staged);
        }
    }

    private static bool IsLegacySunny(string path, string id)
    {
        if (!File.Exists(path)) return false;
        try { return WorkerRegistration.IsOwned(XDocument.Load(path), id); }
        catch (System.Xml.XmlException) { return false; }
    }

    private static void Pause() { if (!Console.IsInputRedirected) { Console.WriteLine("아무 키나 누르면 종료합니다."); Console.ReadKey(true); } }
}
