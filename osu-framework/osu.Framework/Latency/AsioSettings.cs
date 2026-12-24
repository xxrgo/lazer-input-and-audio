// Licensed under the MIT Licence. See LICENCE at the repository root.

using System;
using System.Collections.Generic;

namespace osu.Framework.Latency
{
    /// <summary>
    /// Requests are applied by the audio thread between plays. Reading these properties
    /// never loads BASSASIO or contacts a driver.
    /// </summary>
    public static class AsioSettings
    {
        /// <summary>Exact driver name, or empty for the first available driver.</summary>
        public static string RequestedDevice => request.Device;

        /// <summary>Frames per callback, or zero for the driver default.</summary>
        public static int RequestedBufferFrames => request.BufferFrames;

        /// <summary>Zero-based stereo playback pair. Zero selects outputs 1/2.</summary>
        public static int RequestedOutputPair => request.OutputPair;

        // Publish the device, buffer and output pair as one request.
        public static void Configure(string device, int frames, int outputPair = 0)
        {
            var current = request;
            if (current.Device != device || current.BufferFrames != frames || current.OutputPair != outputPair)
                request = new AsioRequest(device, frames, current.Refresh, outputPair);
        }

        public static string Status => status;
        public static IReadOnlyList<string> DeviceNames => choices.Names;

        /// <summary>Supported frame counts from the last driver attempt, excluding the default sentinel.</summary>
        public static IReadOnlyList<int> BufferSizes => choices.Sizes;
        public static int OutputPairCount => choices.OutputPairs;

        /// <summary>Request a fresh enumeration and retry after a fallback, only while opted in.</summary>
        public static void RequestRefresh()
        {
            if (LatencyLab.Has(LatencyMode.AsioOutput))
                request = request with { Refresh = unchecked(request.Refresh + 1) };
        }

        private static volatile AsioRequest request = new AsioRequest(string.Empty, 0, 0);
        private static volatile string status = "Off";
        private sealed record DriverChoices(IReadOnlyList<string> Names, IReadOnlyList<int> Sizes, int OutputPairs = 0);
        private static readonly DriverChoices empty = new DriverChoices(Array.Empty<string>(), Array.Empty<int>());
        private static volatile DriverChoices choices = empty;

        internal static AsioRequest Request => request;
        internal static void SetStatus(string value) => status = value;
        internal static void SetDevices(string[] names, IReadOnlyList<int> sizes, int outputPairs = 0) =>
            choices = new DriverChoices(Array.AsReadOnly(names), sizes, outputPairs);
        internal static void ClearDevices() => choices = empty;
    }
}
