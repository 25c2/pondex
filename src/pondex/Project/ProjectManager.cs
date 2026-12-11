using System.Security.Cryptography;
using System.Text;
using pondex.Utility;

namespace pondex.Project;

public sealed class ProjectManager : IDisposable
{
    private readonly ProjectSerializer _serializer;
    private readonly SemaphoreSlim _operationGate = new(1, 1);
    private readonly object _stateLock = new();
    private ProjectModel _current = new();
    private string? _currentPath;
    private bool _isDirty;
    private string? _protectedSourcePath;
    private long _stateVersion;
    private long _shortcutBindingsVersion;

    internal long ShortcutBindingsVersion => Interlocked.Read(ref _shortcutBindingsVersion);
    private long _replaceRequestId;

    public ProjectManager(ProjectSerializer serializer)
    {
        _serializer = serializer;
    }

    public ProjectModel Current
    {
        get
        {
            lock (_stateLock)
            {
                return _current;
            }
        }
    }

    public string? CurrentPath
    {
        get
        {
            lock (_stateLock)
            {
                return _currentPath;
            }
        }
    }

    public bool IsDirty
    {
        get
        {
            lock (_stateLock)
            {
                return _isDirty;
            }
        }
    }

    public bool RequiresSaveAs
    {
        get
        {
            lock (_stateLock)
            {
                return _protectedSourcePath is not null
                    && string.Equals(_currentPath, _protectedSourcePath, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    public event EventHandler? ProjectChanged;

    public ProjectSaveResult? LastSaveResult { get; private set; }

    public void New()
    {
        Interlocked.Increment(ref _replaceRequestId);
        lock (_stateLock)
        {
            _current = new ProjectModel();
            Interlocked.Increment(ref _shortcutBindingsVersion);
            _currentPath = null;
            _protectedSourcePath = null;
            _isDirty = false;
            _stateVersion++;
        }

        ProjectChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task<bool> OpenAsync(
        string path,
        Func<ProjectModel, string, bool>? authorize = null,
        CancellationToken cancellationToken = default)
    {
        var requestId = Interlocked.Increment(ref _replaceRequestId);
        await _operationGate.WaitAsync(cancellationToken).ConfigureAwait(true);
        try
        {
            var (fullPath, candidate) = await Task.Run(async () =>
            {
                var resolved = ProjectPath.GetSafeFullPath(path, "プロジェクトパス");
                return (resolved, await _serializer.LoadAsync(resolved, cancellationToken).ConfigureAwait(false));
            }, cancellationToken).ConfigureAwait(true);
            if (requestId != Interlocked.Read(ref _replaceRequestId)
                || (authorize is not null && !authorize(candidate, fullPath)))
            {
                return false;
            }

            lock (_stateLock)
            {
                if (requestId != Interlocked.Read(ref _replaceRequestId))
                {
                    return false;
                }

                var backup = path.EndsWith(".pondex.bak", StringComparison.OrdinalIgnoreCase)
                    || fullPath.EndsWith(".pondex.bak", StringComparison.OrdinalIgnoreCase);
                _protectedSourcePath = candidate.IsPonDashiImport || candidate.LoadWarnings.Count > 0 || backup ? fullPath : null;
                _current = candidate;
                Interlocked.Increment(ref _shortcutBindingsVersion);
                _currentPath = fullPath;
                _isDirty = candidate.IsPonDashiImport || backup;
                _stateVersion++;
            }

            ProjectChanged?.Invoke(this, EventArgs.Empty);
            return true;
        }
        finally
        {
            _operationGate.Release();
        }
    }

    public Task SaveAsync(CancellationToken cancellationToken = default) => SaveAsync(null, cancellationToken);

    internal async Task SaveAsync(OperationTiming? timing, CancellationToken cancellationToken = default)
    {
        using (timing?.Measure("operation_gate"))
        {
            await _operationGate.WaitAsync(cancellationToken).ConfigureAwait(true);
        }
        try
        {
            ProjectModel current;
            ProjectModel snapshot;
            string currentPath;
            string? protectedSource;
            long stateVersion;
            lock (_stateLock)
            {
                current = _current;
                currentPath = _currentPath
                    ?? throw new InvalidOperationException("保存先が未設定です。Save Asを使用してください。");
                EnsureSafeSavePath(currentPath);
                protectedSource = _protectedSourcePath;
                stateVersion = _stateVersion;
                using (timing?.Measure("snapshot")) { snapshot = _serializer.CreateSnapshot(current); }
            }

            LastSaveResult = null;
            var destination = new ProjectSaveDestination(currentPath, current.FileRevision);
            LastSaveResult = await SaveWithRevisionAsync(destination, snapshot, timing, protectedSource, cancellationToken).ConfigureAwait(true);

            var changed = false;
            lock (_stateLock)
            {
                if (ReferenceEquals(_current, current)) { current.FileRevision = LastSaveResult.FileRevision; }
                if (ReferenceEquals(_current, current)
                    && _stateVersion == stateVersion
                    && string.Equals(_currentPath, currentPath, StringComparison.OrdinalIgnoreCase))
                {
                    _isDirty = false;
                    changed = true;
                }
            }

            if (changed)
            {
                ProjectChanged?.Invoke(this, EventArgs.Empty);
            }
        }
        finally
        {
            _operationGate.Release();
        }
    }

    public Task SaveAsAsync(string path, CancellationToken cancellationToken = default) => SaveAsAsync(path, null, cancellationToken);

    internal async Task SaveAsAsync(string path, OperationTiming? timing, CancellationToken cancellationToken = default)
    {
        ProjectSaveDestination destination;
        using (timing?.Measure("destination_path"))
        {
            destination = await ProjectSaveDestination.CaptureAsync(path, cancellationToken).ConfigureAwait(true);
        }
        await SaveAsAsync(destination, timing, cancellationToken).ConfigureAwait(true);
    }

    internal async Task SaveAsAsync(ProjectSaveDestination destination, OperationTiming? timing, CancellationToken cancellationToken = default)
    {
        using (timing?.Measure("operation_gate"))
        {
            await _operationGate.WaitAsync(cancellationToken).ConfigureAwait(true);
        }
        try
        {
            ProjectModel current;
            ProjectModel snapshot;
            string? oldPath;
            long stateVersion;
            Dictionary<Guid, string> approvedPaths;
            string? revision;
            string? protectedSource;
            lock (_stateLock)
            {
                current = _current;
                approvedPaths = new Dictionary<Guid, string>(current.ApprovedSoundPaths);
                revision = current.FileRevision;
                protectedSource = _protectedSourcePath;
                oldPath = _currentPath;
                stateVersion = _stateVersion;
                using (timing?.Measure("snapshot")) { snapshot = _serializer.CreateSnapshot(current); }
            }

            var newPath = destination.Path;
            lock (_stateLock) { EnsureSafeSavePath(newPath); }
            if (current.IsPonDashiImport && !string.Equals(Path.GetExtension(newPath), ".pondex", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("無印ポン出しくんから読み込んだプロジェクトは .pondex 形式で保存してください。");
            }

            using (timing?.Measure("rebase_paths"))
            {
                await Task.Run(() =>
                {
                    foreach (var sound in snapshot.Sounds)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (string.IsNullOrWhiteSpace(sound.File)) { continue; }
                        var resolvedPath = approvedPaths.TryGetValue(sound.Id, out var approved)
                            ? approved : ResolveSoundPath(sound, oldPath);
                        sound.File = ProjectPath.ToStoredPath(newPath, resolvedPath);
                    }
                }, cancellationToken).ConfigureAwait(true);
            }

            LastSaveResult = null;
            var sameDestination = string.Equals(newPath, oldPath, StringComparison.OrdinalIgnoreCase);
            if (sameDestination && !string.Equals(revision, destination.Revision, StringComparison.Ordinal))
            {
                throw new IOException("別のウィンドウまたはアプリがプロジェクトを変更しました。変更を残すには別の名前で保存してください。");
            }
            LastSaveResult = await SaveWithRevisionAsync(destination, snapshot, timing, protectedSource, cancellationToken).ConfigureAwait(true);

            var changed = false;
            lock (_stateLock)
            {
                if (sameDestination && ReferenceEquals(_current, current)) { current.FileRevision = LastSaveResult.FileRevision; }
                if (ReferenceEquals(_current, current) && _stateVersion == stateVersion)
                {
                    var storedPaths = snapshot.Sounds.ToDictionary(sound => sound.Id, sound => sound.File);
                    foreach (var sound in current.Sounds)
                    {
                        if (storedPaths.TryGetValue(sound.Id, out var storedPath))
                        {
                            sound.File = storedPath;
                        }
                    }

                    _currentPath = newPath;
                    current.IsPonDashiImport = false;
                    current.FileRevision = LastSaveResult.FileRevision;
                    _isDirty = false;
                    _stateVersion++;
                    changed = true;
                }
            }

            if (changed)
            {
                ProjectChanged?.Invoke(this, EventArgs.Empty);
            }
        }
        finally
        {
            _operationGate.Release();
        }
    }

    private Task<ProjectSaveResult> SaveWithRevisionAsync(ProjectSaveDestination destination, ProjectModel snapshot,
        OperationTiming? timing, string? protectedSource, CancellationToken cancellationToken) => Task.Run(() =>
    {
        var path = destination.Path;
        // Use the canonical destination so separate instances cannot both pass
        // a revision check and then replace the same file.
        var lockId = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            OperatingSystem.IsWindows() ? path.ToUpperInvariant() : path)));
        using var gate = new Mutex(false, $"pondex-save-{lockId}");
        var acquired = false;
        try
        {
            using (timing?.Measure("file_gate"))
            {
                try
                {
                    var started = System.Diagnostics.Stopwatch.StartNew();
                    do
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        acquired = gate.WaitOne(100);
                    }
                    while (!acquired && started.Elapsed < TimeSpan.FromSeconds(5));
                }
                catch (AbandonedMutexException) { acquired = true; }
            }
            if (!acquired) { throw new IOException("別のウィンドウが保存中です。時間をおいてやり直してください。"); }
            return _serializer.SaveAsync(path, snapshot, timing, cancellationToken, destination, protectedSource).GetAwaiter().GetResult();
        }
        finally
        {
            if (acquired) { gate.ReleaseMutex(); }
        }
    }, cancellationToken);

    private void EnsureSafeSavePath(string path)
    {
        if (string.Equals(path, _protectedSourcePath, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(_current.IsPonDashiImport
                ? "元のポン出しくんファイルには上書きできません。別の .pondex ファイルに保存してください。"
                : "読込時に一部の設定を復元できなかったため、元ファイルには上書きできません。別の名前で保存してください。");
        }
    }

    public SoundDefinition AddSound(string audioFilePath)
    {
        SoundDefinition sound;
        lock (_stateLock)
        {
            if (_current.Sounds.Count >= ProjectLimits.MaxSounds)
            {
                throw new InvalidOperationException($"音源は最大{ProjectLimits.MaxSounds}件まで追加できます。");
            }

            var storedPath = _currentPath is null
                ? ProjectPath.GetSafeFullPath(audioFilePath, "音源パス")
                : ProjectPath.ToStoredPath(_currentPath, audioFilePath);
            if (storedPath.Length > ProjectLimits.MaxPathLength)
            {
                throw new InvalidOperationException($"音源パスが長すぎます（上限 {ProjectLimits.MaxPathLength}文字）。");
            }

            var soundName = Path.GetFileNameWithoutExtension(audioFilePath);
            if (soundName.Length > ProjectLimits.MaxNameLength)
            {
                soundName = soundName[..ProjectLimits.MaxNameLength];
            }

            sound = new SoundDefinition
            {
                Id = Guid.NewGuid(),
                Name = soundName,
                File = storedPath
            };
            _current.ApprovedSoundPaths[sound.Id] = ResolveSoundPath(sound, _currentPath);
            _current.Sounds.Add(sound);
            Interlocked.Increment(ref _shortcutBindingsVersion);
            MarkDirtyLocked();
        }

        ProjectChanged?.Invoke(this, EventArgs.Empty);
        return sound;
    }

    public void ReplaceSoundFile(SoundDefinition sound, string audioFilePath)
    {
        ArgumentNullException.ThrowIfNull(sound);
        ArgumentException.ThrowIfNullOrWhiteSpace(audioFilePath);
        lock (_stateLock)
        {
            var storedPath = _currentPath is null
                ? ProjectPath.GetSafeFullPath(audioFilePath, "音源パス")
                : ProjectPath.ToStoredPath(_currentPath, audioFilePath);
            if (storedPath.Length > ProjectLimits.MaxPathLength)
            {
                throw new InvalidOperationException($"音源パスが長すぎます（上限 {ProjectLimits.MaxPathLength}文字）。");
            }

            sound.File = storedPath;
            _current.ApprovedSoundPaths[sound.Id] = ResolveSoundPath(sound, _currentPath);
            MarkDirtyLocked();
        }

        ProjectChanged?.Invoke(this, EventArgs.Empty);
    }

    public string ResolveSoundPath(SoundDefinition sound)
    {
        ArgumentNullException.ThrowIfNull(sound);
        lock (_stateLock)
        {
            return ResolveSoundPath(sound, _currentPath);
        }
    }

    internal string ResolvePlaybackPath(SoundDefinition sound) => SnapshotPlaybackPath(sound).Resolve();

    internal PlaybackPath SnapshotPlaybackPath(SoundDefinition sound)
    {
        lock (_stateLock) { return CreatePlaybackPath(sound); }
    }

    internal (string Name, PlaybackPath Path)[] SnapshotPlaybackPaths()
    {
        lock (_stateLock)
        {
            return _current.Sounds.Select(sound => (sound.Name, CreatePlaybackPath(sound))).ToArray();
        }
    }

    private PlaybackPath CreatePlaybackPath(SoundDefinition sound) =>
        new(sound.File, _currentPath, _current.ApprovedSoundPaths.GetValueOrDefault(sound.Id));

    public void MarkDirty() => MarkDirty(shortcutBindingsChanged: true);

    internal void MarkDirty(bool shortcutBindingsChanged)
    {
        lock (_stateLock)
        {
            if (shortcutBindingsChanged) { Interlocked.Increment(ref _shortcutBindingsVersion); }
            MarkDirtyLocked();
        }

        ProjectChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose() => _operationGate.Dispose();

    private static string ResolveSoundPath(SoundDefinition sound, string? projectPath) =>
        PlaybackPath.Resolve(sound.File, projectPath);

    private void MarkDirtyLocked()
    {
        _isDirty = true;
        _stateVersion++;
    }
}
