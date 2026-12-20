using System;
using System.Collections.Generic;
using System.Linq;

namespace TipCL.Services;

public static class TaskStore
{
	private static readonly List<TaskRow> _rows = new List<TaskRow>();

	// list_tasks replays up to 80 terminal results on reconnect. Keep dismissals
	// within the same window; a newly announced/running ID starts a new lifetime.
	private static readonly List<string> _dismissed = new List<string>();

	private static void Dismiss(string id)
	{
		_dismissed.Remove(id);
		_dismissed.Add(id);
		if (_dismissed.Count > 80) _dismissed.RemoveAt(0);
	}

	public static string PlaceholderTitle => I18n.L("任务");

	public static IReadOnlyList<TaskRow> Rows => _rows;

	public static int RunningCount => _rows.Count((TaskRow r) => !r.Finished);

	public static TaskRow? Newest => _rows.LastOrDefault((TaskRow r) => !r.Finished) ?? _rows.LastOrDefault();

	public static event Action<TaskRow>? Added;

	public static event Action<TaskRow>? Updated;

	public static event Action? Cleared;

	public static TaskRow? Get(string id)
	{
		return _rows.FirstOrDefault((TaskRow r) => r.Id == id);
	}

	public static void Handle(BridgeEvent ev)
	{
		switch (ev.Event)
		{
		case "task_added":
			if (!string.IsNullOrEmpty(ev.TaskId) && Get(ev.TaskId) == null)
			{
				_dismissed.Remove(ev.TaskId);
				TaskRow taskRow2 = new TaskRow
				{
					Id = ev.TaskId,
					Title = (string.IsNullOrEmpty(ev.Title) ? PlaceholderTitle : ev.Title)
				};
				_rows.Add(taskRow2);
				TaskStore.Added?.Invoke(taskRow2);
			}
			break;
		case "progress":
		{
			TaskRow taskRow4 = Get(ev.TaskId);
			if (taskRow4 != null)
			{
				Fmt.SplitMsg(ev.Message, out string status, out string speed);
				taskRow4.Status = (string.IsNullOrEmpty(status) ? taskRow4.Status : status);
				taskRow4.Speed = speed;
				taskRow4.Indeterminate = ev.Total <= 0;
				if (ev.Total > 0)
				{
					taskRow4.Progress = Clamp.Of((double)ev.Current * 100.0 / (double)ev.Total, 0.0, 100.0);
				}
				TaskStore.Updated?.Invoke(taskRow4);
			}
			break;
		}
		case "log":
		{
			TaskRow taskRow3 = Get(ev.TaskId);
			if (taskRow3 != null)
			{
				taskRow3.Append(ev.Text);
				TaskStore.Updated?.Invoke(taskRow3);
			}
			break;
		}
		case "finished":
		{
			TaskRow taskRow = Get(ev.TaskId);
			if (taskRow != null)
			{
				taskRow.Finished = true;
				taskRow.Success = ev.Success;
				taskRow.Indeterminate = false;
				taskRow.Progress = (ev.Success ? 100.0 : taskRow.Progress);
				taskRow.Status = ((!string.IsNullOrEmpty(ev.Message)) ? ev.Message : (ev.Success ? I18n.L("已完成") : I18n.L("失败")));
				taskRow.Speed = "";
				TaskStore.Updated?.Invoke(taskRow);
				if (TrimFinishedHistory(taskRow)) TaskStore.Cleared?.Invoke();
			}
			break;
		}
		}
	}

	// A live worker must remain addressable for progress, logs, cancellation and its terminal event.
	private static bool TrimFinishedHistory(TaskRow? justFinished = null)
	{
		int excess = _rows.Count(row => row.Finished) - 60;
		return excess > 0 && _rows.RemoveAll(row => row.Finished && row != justFinished && excess-- > 0) > 0;
	}

	public static void ClearFinished()
	{
		foreach (TaskRow row in _rows.Where(r => r.Finished)) Dismiss(row.Id);
		_rows.RemoveAll((TaskRow r) => r.Finished);
		TaskStore.Cleared?.Invoke();
	}

	public static bool Remove(string id)
	{
		TaskRow taskRow = Get(id);
		if (taskRow == null || !taskRow.Finished)
		{
			return false;
		}
		Dismiss(id);
		_rows.Remove(taskRow);
		TaskStore.Cleared?.Invoke();
		return true;
	}

	public static bool Reconcile(IReadOnlyList<(string Id, string Title)> running, IReadOnlyList<(string Id, bool Success, string Message)> finished)
	{
		bool flag = false;
		foreach (var (text, text2) in running)
		{
			if (!string.IsNullOrEmpty(text) && Get(text) == null)
			{
				_dismissed.Remove(text);
				TaskRow taskRow = new TaskRow
				{
					Id = text,
					Title = (string.IsNullOrEmpty(text2) ? PlaceholderTitle : text2)
				};
				_rows.Add(taskRow);
				TaskStore.Added?.Invoke(taskRow);
				flag = true;
			}
		}
		foreach (var (text3, flag2, text4) in finished)
		{
			if (!string.IsNullOrEmpty(text3) && !_dismissed.Contains(text3))
			{
				TaskRow taskRow2 = Get(text3);
				if (taskRow2 == null)
				{
					taskRow2 = new TaskRow
					{
						Id = text3,
						Title = PlaceholderTitle
					};
					_rows.Add(taskRow2);
					TaskStore.Added?.Invoke(taskRow2);
				}
				else if (taskRow2.Finished && taskRow2.Success == flag2)
				{
					continue;
				}
				taskRow2.Finished = true;
				taskRow2.Success = flag2;
				taskRow2.Indeterminate = false;
				taskRow2.Progress = (flag2 ? 100.0 : taskRow2.Progress);
				taskRow2.Status = ((!string.IsNullOrEmpty(text4)) ? text4 : (flag2 ? I18n.L("已完成") : I18n.L("失败")));
				taskRow2.Speed = "";
				TaskStore.Updated?.Invoke(taskRow2);
				flag = true;
			}
		}
		flag |= TrimFinishedHistory();
		if (flag)
		{
			TaskStore.Cleared?.Invoke();
		}
		return flag;
	}
}
