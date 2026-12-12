using CommunityToolkit.Mvvm.ComponentModel;
using GamingHub.Core.Models;

namespace GamingHub.App.ViewModels;

public partial class DuplicateFileViewModel : ViewModelBase
{
    [ObservableProperty] private bool _isSelected;

    public DuplicateFile Model { get; }
    public bool IsKeepCandidate { get; set; }

    public DuplicateFileViewModel(DuplicateFile model) => Model = model;

    public string FileName => Model.FileName;
    public string Directory => Model.Directory;
    public string Path => Model.Path;
    public string SizeDisplay => Format.Bytes(Model.Size);
    public string DateDisplay => Model.LastWriteUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm");
}

public partial class DuplicateGroupViewModel : ViewModelBase
{
    private readonly DuplicateGroup _group;

    public System.Collections.ObjectModel.ObservableCollection<DuplicateFileViewModel> Files { get; } = new();

    public DuplicateGroupViewModel(DuplicateGroup group)
    {
        _group = group;
        // Das Original (ohne Kopie-Suffix) bleibt erhalten, sonst die älteste Datei.
        var ordered = group.Files
            .OrderByDescending(f => string.Equals(f.Path, group.OriginalPath, StringComparison.OrdinalIgnoreCase))
            .ThenBy(f => f.LastWriteUtc)
            .ToList();
        for (int i = 0; i < ordered.Count; i++)
        {
            var vm = new DuplicateFileViewModel(ordered[i]) { IsKeepCandidate = i == 0 };
            Files.Add(vm);
        }
    }

    public string Hash => _group.Hash;
    public int CopyCount => Files.Count;
    public long FileSize => _group.FileSize;
    public string SizeDisplay => Format.Bytes(_group.FileSize);
    public string WastedDisplay => Format.Bytes(_group.WastedBytes);
    public string Header => Files.Count == 0
        ? "Leere Gruppe"
        : $"{Files.Count}× · {Files[0].FileName} · {SizeDisplay} je Datei";
    public string ReclaimText => $"Freigebbar: {WastedDisplay}";

    public IEnumerable<string> SelectedPaths => Files.Where(f => f.IsSelected).Select(f => f.Path);
    public IEnumerable<DuplicateFileViewModel> SelectedFiles => Files.Where(f => f.IsSelected);

    public void SelectAllButOne()
    {
        bool keepTaken = false;
        foreach (var f in Files)
        {
            if (f.IsKeepCandidate && !keepTaken)
            {
                keepTaken = true;
                f.IsSelected = false;
            }
            else
            {
                f.IsSelected = true;
            }
        }
    }

    public void SelectNone()
    {
        foreach (var f in Files)
            f.IsSelected = false;
    }

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void SelectAllButOneFiles() => SelectAllButOne();

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void SelectNoFiles() => SelectNone();
}

/// <summary>Eine Zeile im Große-Dateien-Modus des Cleanups.</summary>
public partial class LargeFileItemViewModel : ViewModelBase
{
    [ObservableProperty] private bool _isSelected;

    public LargeFileItem Model { get; }

    public LargeFileItemViewModel(LargeFileItem model) => Model = model;

    public string FileName => Model.FileName;
    public string Directory => Model.DirectoryName;
    public string Path => Model.Path;
    public string SizeDisplay => Format.Bytes(Model.Size);
    public string DateDisplay => Model.LastWriteUtc.ToLocalTime().ToString("dd.MM.yyyy");
    public string AgeText
    {
        get
        {
            var age = DateTime.UtcNow - Model.LastWriteUtc;
            if (age.TotalDays >= 365) return $"{(int)(age.TotalDays / 365)} Jahr(e) alt";
            if (age.TotalDays >= 30) return $"{(int)age.TotalDays} Tage alt";
            return $"{(int)Math.Max(1, age.TotalDays)} Tag(e) alt";
        }
    }
}
