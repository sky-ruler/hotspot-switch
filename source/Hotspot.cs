using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace HotspotSwitch
{
    enum Power { Unknown, Off, Changing, On }
    enum Kind { Wifi, Vpn, Other }

    // One controller per Windows connection profile. The power state is global.
    interface IRadio
    {
        Power State { get; }
        uint? Clients { get; }
        Task Start();
        Task Stop();
    }

    sealed class Source
    {
        public Guid Id;
        public Kind Kind;
        public string Name, Profile, Problem, Detail;
        public IRadio Radio;
        public bool Ready { get { return Radio != null && String.IsNullOrEmpty(Problem); } }
        public string Label { get { return Kind == Kind.Vpn ? "VPN" : "Regular Wi-Fi"; } }
        public string Summary
        {
            get
            {
                string mode = Kind == Kind.Vpn ? "VPN" : "Wi-Fi";
                var text = Detail ?? Name;
                return String.IsNullOrEmpty(text) || String.Equals(mode, text, StringComparison.OrdinalIgnoreCase)
                    ? mode : mode + "  \u00b7  " + text;
            }
        }

        public bool Matches(Source other)
        {
            return other != null && Id != Guid.Empty && Id == other.Id && Kind == other.Kind
                && Profile == other.Profile && Name == other.Name;
        }
    }

    // Windows reports completed sharing intervals. The last interval can trail
    // the live radio, particularly just after a restart.
    sealed class SharingReport
    {
        public Source Source;
        public DateTimeOffset SharedUntil, UnsharedUntil;
        public const int MaxAgeSeconds = 75;

        public static SharingReport Latest(IEnumerable<SharingReport> reports, DateTimeOffset now)
        {
            var rows = reports.ToArray();
            var fresh = rows.Where(r => r.Source != null && r.Source.Id != Guid.Empty
                && r.SharedUntil <= now && r.SharedUntil > now.AddSeconds(-MaxAgeSeconds)
                && r.SharedUntil > r.UnsharedUntil).ToArray();
            if (fresh.Length != 1) return null;
            var hit = fresh[0];
            // If Windows has already logged a newer batch on another adapter,
            // an old interval can be the tail of a previous session.
            if (rows.Any(r => r.UnsharedUntil > hit.SharedUntil.AddSeconds(3))) return null;
            return hit;
        }
    }

    sealed class Snapshot
    {
        public Power State;
        public uint? Clients;
        public IRadio Radio;
        public readonly List<Source> Sources = new List<Source>();
        public SharingReport Sharing;
        public string Notice;
        public bool Stable { get { return State == Power.On || State == Power.Off; } }

        public Source Resolve(Source choice)
        {
            if (choice == null || !choice.Ready || choice.Kind == Kind.Other)
                throw new InvalidOperationException("Choose an available source.");
            var matches = Sources.Where(x => x.Id == choice.Id).ToArray();
            if (matches.Length != 1 || !choice.Matches(matches[0]) || !matches[0].Ready)
                throw new InvalidOperationException("That connection changed. Check the source and try again.");
            return matches[0];
        }
    }

    sealed class Controller
    {
        readonly Func<Snapshot> scan;
        int busy;
        public Controller(Func<Snapshot> scan) { this.scan = scan; }

        static async Task WaitFor(IRadio radio, Power expected)
        {
            for (int i = 0; i < 20; i++)
            {
                if (radio.State == expected) return;
                await Task.Delay(150);
            }
            throw new InvalidOperationException("Windows did not confirm the change. Check Mobile hotspot in Settings.");
        }

        static void RequireState(Snapshot now, Power expected)
        {
            if (!now.Stable || now.State != expected || now.Radio == null || now.Radio.State != expected)
                throw new InvalidOperationException("The hotspot state changed. Review it and try again.");
        }

        public async Task TurnOff()
        {
            if (Interlocked.Exchange(ref busy, 1) != 0) throw new InvalidOperationException("A change is in progress.");
            try
            {
                var now = scan();
                RequireState(now, Power.On);
                await now.Radio.Stop();
                await WaitFor(now.Radio, Power.Off);
            }
            finally { Volatile.Write(ref busy, 0); }
        }

        // The displayed state is part of the user's choice. Never turn a start
        // into a restart or substitute a different connection, even on failure.
        public async Task Apply(Source choice, Power displayed)
        {
            if (Interlocked.Exchange(ref busy, 1) != 0) throw new InvalidOperationException("A change is in progress.");
            try
            {
                var now = scan();
                RequireState(now, displayed);
                var target = now.Resolve(choice);
                if (displayed == Power.On)
                {
                    if (target.Radio.State != Power.On)
                        throw new InvalidOperationException("The hotspot is changing. Refresh and try again.");
                    await now.Radio.Stop();
                    await WaitFor(now.Radio, Power.Off);
                    // A restart can change both the active profiles and their capabilities.
                    now = scan();
                    RequireState(now, Power.Off);
                    target = now.Resolve(choice);
                }
                if (target.Radio.State != Power.Off)
                    throw new InvalidOperationException("Another hotspot operation started. Refresh and try again.");
                await target.Radio.Start();
                await WaitFor(target.Radio, Power.On);
                var after = scan();
                RequireState(after, Power.On);
                after.Resolve(choice);
            }
            finally { Volatile.Write(ref busy, 0); }
        }
    }
}
