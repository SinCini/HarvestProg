//using System;
//using System.Collections.Generic;
//using System.Linq;
//using HarvestProg.Data;
//using HarvestProg.Structs;
//using Dalamud.Game.ClientState.Objects.SubKinds;
//using Dalamud.Plugin.Services;
//using Lumina.Excel.Sheets;

//namespace HarvestProg.Internal;

//internal class GameData : IGameData
//{
//    public const   int                       CurrentVersion = 3;
//    private static Crops?                    _crops;
//    private static Plots?                    _plots;
//    private static Dictionary<uint, string>? _worldNames;
//    private static Dictionary<string, uint>? _worldIds;
//    private static int                       _subscribers;

//    public bool Valid { get; private set; } = true;

//    public int Version
//        => CurrentVersion;

//    private static InvalidOperationException NotReadyException()
//        => new("Accessing Accountant.GameData before Initialize.");

//    public (CropData Data, string Name) FindCrop(uint itemId)
//        => _crops?.Find(itemId) ?? throw NotReadyException();

//    public CropData FindCrop(string name)
//        => _crops?.Find(name) ?? throw NotReadyException();

//    public Item? FindMap(uint itemId)
//        => _maps == null ? throw NotReadyException() : _maps.Find(itemId);

//    public int GetNumWards(InternalHousingZone zone = InternalHousingZone.Mist)
//        => _plots?.GetNumWards(zone) ?? throw NotReadyException();

//    public int GetNumPlots(InternalHousingZone zone = InternalHousingZone.Mist)
//        => _plots?.GetNumPlots(zone) ?? throw NotReadyException();

//    public PlotSize GetPlotSize(InternalHousingZone zone, ushort plot)
//        => _plots?.GetSize(zone, plot) ?? throw NotReadyException();

//    public IEnumerable<(string Name, uint Id)> Worlds()
//        => _worldNames!.Select(w => (w.Value, w.Key));

//    public bool IsValidWorldId(uint id)
//        => _worldNames!.ContainsKey(id);

//    public string GetWorldName(uint id)
//        => _worldNames!.TryGetValue(id, out var ret)
//            ? ret
//            : $"Unknown World {id}";

//    public string GetWorldName(IPlayerCharacter player)
//        => GetWorldName(player.HomeWorld.RowId);

//    public uint GetWorldId(string worldName)
//        => _worldIds!.TryGetValue(worldName, out var ret)
//            ? ret
//            : throw new ArgumentOutOfRangeException($"{worldName} is not a valid world id.");

//    public GameData(IPluginLog log, IGameGui gui, IClientState state, IFramework framework, IDataManager data, IObjectTable objects)
//    {
//        _crops     ??= new Crops(log, data);
//        _maps      ??= new Maps(data);
//        _plots     ??= new Plots(data);
//        SetupWorlds(data);
//        ++_subscribers;
//        Localization.Initialize(data);
//    }

//    private static void SetupWorlds(IDataManager data)
//    {
//        if (_worldNames != null)
//            return;

//        var sheet = data.GameData.GetExcelSheet<World>()!;
//        _worldNames = sheet.Where(IsValid)
//            .ToDictionary(w => w.RowId, w => w.Name.ExtractText());
//        _worldIds = _worldNames.ToDictionary(kvp => kvp.Value, kvp => kvp.Key);
//    }

//    private static bool IsValid(World world)
//    {
//        if (world.Name.IsEmpty)
//            return false;

//        if (world.DataCenter.RowId is 0)
//            return false;

//        if (world.IsPublic)
//            return true;

//        return char.IsUpper((char)world.Name.Data.Span[0]);
//    }

//    public void Dispose()
//    {
//        if (!Valid)
//            return;

//        Valid = false;
//    }
//}
