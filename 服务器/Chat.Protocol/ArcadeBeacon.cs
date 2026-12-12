using System;

#nullable enable
#if LOGIC_NETWORK_TRANSPORT
// Hot-loaded transport owns new models; the installed host may predate beacons.
using Chat.Protocol;
namespace Logic.Network.Transport
#else
namespace Chat.Protocol
#endif
{
    /// <summary>Host-published lobby placement. OwnerId is a game identity, not connection authority.</summary>
    public sealed class ArcadeBeacon
    {
        /// <summary>Exact game scene identifier.</summary>
        public string Scene { get; set; } = "";
        /// <summary>Positive game actor identity, preserved as Int64.</summary>
        public long OwnerId { get; set; }
        /// <summary>Whether the beacon is currently placed.</summary>
        public bool Placed { get; set; }
        /// <summary>World X coordinate.</summary>
        public double X { get; set; }
        /// <summary>World Y coordinate.</summary>
        public double Y { get; set; }
        /// <summary>World Z coordinate.</summary>
        public double Z { get; set; }
        /// <summary>Rotation in degrees.</summary>
        public double Yaw { get; set; }
        /// <summary>Serialize the complete placement, rejecting non-finite numbers.</summary>
        public JsonValue ToJson() => JsonValue.Object(("scene", Scene), ("ownerId", OwnerId), ("placed", Placed),
            ("x", JsonValue.Of(X)), ("y", JsonValue.Of(Y)), ("z", JsonValue.Of(Z)), ("yaw", JsonValue.Of(Yaw)));

        /// <summary>Strict types, scene 1..128 non-control characters with no edge whitespace,
        /// positive Int64 owner, finite XYZ within +/-1,000,000 and yaw within +/-360 degrees.</summary>
        public static bool TryParse(JsonValue value, out ArcadeBeacon? beacon)
        {
            beacon = null;
            if (value.Kind != JsonKind.Object) return false;
            string? scene = value.GetString("scene");
            long? owner = value.GetInt64("ownerId");
            bool? placed = value.GetBoolean("placed");
            if (scene == null || scene.Length == 0 || scene.Length > 128 || scene.Trim() != scene
                || owner == null || owner <= 0 || placed == null) return false;
            foreach (char c in scene) if (char.IsControl(c)) return false;
            double? Read(string key) => value.TryGetProperty(key, out JsonValue n) ? n.AsDouble() : null;
            double? x = Read("x"), y = Read("y"), z = Read("z"), yaw = Read("yaw");
            if (!Bounded(x, 1000000) || !Bounded(y, 1000000) || !Bounded(z, 1000000) || !Bounded(yaw, 360)) return false;
            beacon = new ArcadeBeacon { Scene = scene, OwnerId = owner.Value, Placed = placed.Value,
                X = x!.Value, Y = y!.Value, Z = z!.Value, Yaw = yaw!.Value };
            return true;
        }
        private static bool Bounded(double? value, double bound) => value.HasValue && Math.Abs(value.Value) <= bound;
    }
}
