using System.Collections.Generic;
using UnityEngine;

namespace NuclearOption.AdaptiveSim.Simulation
{
    /// <summary>
    /// Lightweight, zero-allocation 2D XZ spatial hash grid for fast proximity queries
    /// against active combat hotspots and player/camera positions.
    /// </summary>
    public sealed class SpatialGrid
    {
        private readonly float _cellSize;
        private readonly float _invCellSize;
        private readonly Dictionary<long, List<Vector3>> _hotspotCells = new Dictionary<long, List<Vector3>>(128);
        private readonly Stack<List<Vector3>> _listPool = new Stack<List<Vector3>>(128);
        private readonly List<long> _activeKeys = new List<long>(128);
        private readonly List<Vector3> _allHotspots = new List<Vector3>(32);

        public SpatialGrid(float cellSize = 2000f)
        {
            _cellSize = cellSize;
            _invCellSize = 1f / cellSize;
        }

        public void Clear()
        {
            for (int i = 0; i < _activeKeys.Count; i++)
            {
                long key = _activeKeys[i];
                if (_hotspotCells.TryGetValue(key, out var list))
                {
                    list.Clear();
                    _listPool.Push(list);
                }
            }
            _hotspotCells.Clear();
            _activeKeys.Clear();
            _allHotspots.Clear();
        }

        public void AddHotspot(Vector3 pos)
        {
            _allHotspots.Add(pos);
            int cx = Mathf.FloorToInt(pos.x * _invCellSize);
            int cz = Mathf.FloorToInt(pos.z * _invCellSize);
            long key = PackKey(cx, cz);

            if (!_hotspotCells.TryGetValue(key, out var list))
            {
                list = _listPool.Count > 0 ? _listPool.Pop() : new List<Vector3>(8);
                _hotspotCells[key] = list;
                _activeKeys.Add(key);
            }
            list.Add(pos);
        }

        public bool IsNearAnyHotspot(Vector3 pos, float range)
        {
            int count = _allHotspots.Count;
            if (count == 0) return false;

            float rangeSq = range * range;
            int cellRadius = Mathf.CeilToInt(range * _invCellSize);

            // Fast linear scan when hotspot count is small or cellRadius is large (avoids 81-169 hash lookups per unit)
            if (count <= 32 || cellRadius > 2)
            {
                for (int i = 0; i < count; i++)
                {
                    Vector3 d = _allHotspots[i] - pos;
                    if (d.x * d.x + d.y * d.y + d.z * d.z <= rangeSq)
                    {
                        return true;
                    }
                }
                return false;
            }

            int cx = Mathf.FloorToInt(pos.x * _invCellSize);
            int cz = Mathf.FloorToInt(pos.z * _invCellSize);

            for (int dx = -cellRadius; dx <= cellRadius; dx++)
            {
                for (int dz = -cellRadius; dz <= cellRadius; dz++)
                {
                    if (_hotspotCells.TryGetValue(PackKey(cx + dx, cz + dz), out var list))
                    {
                        for (int i = 0; i < list.Count; i++)
                        {
                            Vector3 d = list[i] - pos;
                            if (d.x * d.x + d.y * d.y + d.z * d.z <= rangeSq)
                            {
                                return true;
                            }
                        }
                    }
                }
            }
            return false;
        }

        private static long PackKey(int cx, int cz)
        {
            return ((long)cx << 32) | (uint)cz;
        }
    }
}
