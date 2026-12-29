// SPDX-License-Identifier: GPL-3.0-or-later
using System.ComponentModel;
using System.Windows.Threading;

namespace Fernlight;

/// <summary>One line in the speaker list.</summary>
public sealed record Speaker(string Id, string Name, bool Chosen);

/// <summary>This PC's volume for Fernlight, and the speaker it plays on.</summary>
sealed class Sound : INotifyPropertyChanged
{
    readonly Engine _engine;
    readonly Settings _settings;
    readonly DispatcherTimer _save = new() { Interval = TimeSpan.FromSeconds(1) };  // not on every step of a drag

    public Sound(Engine engine, Settings settings)
    {
        (_engine, _settings) = (engine, settings);
        _save.Tick += (_, _) => Flush();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>0 to 100. The phone's own volume comes on top of this.</summary>
    public double Volume
    {
        get => Math.Round(_settings.Volume * 100);
        set
        {
            _settings.Volume = Math.Clamp(value, 0, 100) / 100;
            _engine.SetVolume(Loudness);
            _save.Stop();
            _save.Start();
            Changed(nameof(Volume));
        }
    }

    public IReadOnlyList<Speaker> Speakers { get; private set; } = [];

    // Ears hear steps, not amounts: cubing makes half way sound like half as loud.
    double Loudness => Math.Pow(_settings.Volume, 3);

    /// <summary>Hands the remembered choices to a freshly started engine. Call it off the window's thread.</summary>
    public void Apply()
    {
        _engine.SetVolume(Loudness);
        _engine.SetOutput(_settings.Output);
    }

    public async Task RefreshAsync()
    {
        var found = await Task.Run(Engine.Outputs);
        // A chosen speaker that was unplugged falls back to Windows' choice, as the engine does.
        bool present = found.Any(o => o.Id == _settings.Output);
        Speakers = [new Speaker("", "Same as Windows", !present), .. found.Select(o => new Speaker(o.Id, o.Name, o.Id == _settings.Output))];
        Changed(nameof(Speakers));
    }

    public async Task ChooseAsync(Speaker speaker)
    {
        _settings.Output = speaker.Id;
        _settings.Save();
        Speakers = [.. Speakers.Select(s => s with { Chosen = s.Id == speaker.Id })];
        Changed(nameof(Speakers));
        await Task.Run(() => _engine.SetOutput(speaker.Id));
    }

    public void Flush()
    {
        if (!_save.IsEnabled) return;
        _save.Stop();
        _settings.Save();
    }

    void Changed(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
