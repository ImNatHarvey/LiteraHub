namespace LiteraHub.Core.Models;

public sealed record CirculationMaintenanceResult(int Expired, int Allocated, int RemindersCreated, int Deferred);
