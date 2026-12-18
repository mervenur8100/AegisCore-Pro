using System.Collections.ObjectModel;
using System.Windows;
using DriverGuard.Models;

namespace DriverGuard.Services;

public class AuditLogService
{
    public ObservableCollection<AuditLogEntry> Entries { get; } = [];

    public void Log(string category, string action, string status, string details = "")
    {
        var entry = new AuditLogEntry
        {
            Timestamp = DateTime.Now,
            Category = category,
            Action = action,
            Status = status,
            Details = details
        };

        void AddEntry()
        {
            Entries.Insert(0, entry);
            if (Entries.Count > 500)
            {
                Entries.RemoveAt(Entries.Count - 1);
            }
        }

        if (System.Windows.Application.Current?.Dispatcher != null && !System.Windows.Application.Current.Dispatcher.CheckAccess())
        {
            System.Windows.Application.Current.Dispatcher.Invoke(AddEntry);
        }
        else
        {
            AddEntry();
        }
    }
}
