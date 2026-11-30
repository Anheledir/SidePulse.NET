using SidePulse.Core;

// Native smoke tests use the real preparation API rather than manufacture plans
// or duplicate its platform-specific permission/content fingerprint algorithm.
if (args.Length != 5) throw new ArgumentException("Expected target, stage, job, version and runtime.");
UpdateTransaction.Prepare(args[0], args[1], args[2], args[3], args[4], int.MaxValue, 0);
