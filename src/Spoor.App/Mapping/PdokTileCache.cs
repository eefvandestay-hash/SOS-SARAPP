using BruTile;
using BruTile.Cache;
using Spoor.App.Services;

namespace Spoor.App.Mapping;

/// <summary>
/// Koppelt een <see cref="TileStore"/> aan Mapsui/BruTile: eerst lokaal kijken, pas daarna internet.
/// Zo werken vooraf opgeslagen gebieden offline.
/// </summary>
public sealed class FolderTileCache(TileStore store) : IPersistentCache<byte[]>
{
    public void Add(TileIndex index, byte[] tile) => store.Store(index.Level, index.Col, index.Row, tile);

    public void Remove(TileIndex index) => store.Remove(index.Level, index.Col, index.Row);

    public byte[]? Find(TileIndex index) => store.Find(index.Level, index.Col, index.Row);
}
