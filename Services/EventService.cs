using System;
using System.Collections.Generic;
using System.Linq;
using PinToDesk.Common;
using PinToDesk.Models;

namespace PinToDesk.Services
{
    /// <summary>
    /// 事件业务服务，基于 JsonLinesStorage 明文存储（events.jsonl）。
    /// </summary>
    public class EventService : IDisposable
    {
        private readonly JsonLinesStorage<EventItem> _storage;

        public EventService()
        {
            _storage = new JsonLinesStorage<EventItem>(AppPaths.Events);
        }

        /// <summary>加载全部事件，按发生日期 + 开始时间升序</summary>
        public List<EventItem> LoadEvents()
        {
            return _storage.Load()
                .OrderBy(e => e.EventDate)
                .ThenBy(e => e.StartTime)
                .ToList();
        }

        /// <summary>取指定日期的事件，按开始时间升序</summary>
        public List<EventItem> GetEventsOn(DateTime date)
        {
            return _storage.Load()
                .Where(e => e.EventDate.Date == date.Date)
                .OrderBy(e => e.StartTime)
                .ToList();
        }

        /// <summary>持久化保存全部事件</summary>
        public void SaveEvents(IEnumerable<EventItem> items)
        {
            if (items == null) return;
            _storage.QueueSave(items, 300);
        }

        public void Flush() => _storage.Flush();

        public void Dispose() => _storage.Dispose();
    }
}
