using Campaign.Core.Observation;

namespace Campaign.Core;

public static partial class VesselSimulation
{
    private sealed partial class Run
    {
        /// <summary>Kerbalism's rule: a scanner given less than this share of its power stops for the step.</summary>
        private const double ScanPowerShare = 0.9;

        /// <summary>
        /// Powers each switched-on scanner and stores what its coverage earned (<see cref="ScanRules.Pending"/>) on the
        /// vessel's drives. Mapping itself is the main thread's (it needs the orbit); it maps only while this says
        /// <see cref="ScanStatus.Scanning"/>: a scanner whose data finds no room stops, so maps never run ahead of science.
        /// </summary>
        internal void Scan()
        {
            for (int i = 0; i < states.Length; i++)
            {
                if (definitions[i]?.Scanner is not { } scanner) continue;
                if (!states[i].ScannerEnabled)
                {
                    if (states[i].Scan != ScanStatus.Off) states[i] = states[i] with { Scan = ScanStatus.Off };
                    continue;
                }
                double requested = content.Joules(scanner.EcPerSecond) * seconds;
                if (requested > 0 && Supply(i, requested) < requested * ScanPowerShare)
                {
                    states[i] = states[i] with { Scan = ScanStatus.NoPower };
                    continue;
                }

                var status = ScanStatus.Scanning;
                if (scanner.Experiment is not null)
                {
                    var subject = ScanRules.Subject(scanner, conditions.Body.Id);
                    double coverage = campaign.Knowledge.Coverage(conditions.Body.Id, scanner.ScienceKind);
                    double left = ScanRules.Pending(content, campaign, subject, coverage, StoredAnywhere(subject) + delivered.GetValueOrDefault(subject));
                    double pending = left;
                    foreach (int d in DrivesFor(i))
                    {
                        if (left <= DataEpsilon) break;
                        double put = Math.Min(left, Free(d, false));
                        if (put <= 0) continue;
                        states[d] = states[d] with { Drive = states[d].Drive.SetItem(subject, states[d].Drive.GetValueOrDefault(subject) + put) };
                        left -= put;
                    }
                    if (pending - left > 0) states[i] = states[i] with { CollectedMb = states[i].CollectedMb + pending - left };
                    if (left > DataEpsilon) status = ScanStatus.DriveFull;
                }
                states[i] = states[i] with { Scan = status };
            }
        }
    }
}
