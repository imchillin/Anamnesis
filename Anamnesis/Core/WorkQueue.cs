// © Anamnesis.
// Licensed under the MIT license.

namespace Anamnesis.Core;

using Serilog;
using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

/// <summary>
/// A multi-producer, multi-consumer work queue.
/// </summary>
public class WorkQueue
{
	private readonly Channel<WorkItem> queue;
	private readonly ChannelReader<WorkItem> reader;
	private readonly ChannelWriter<WorkItem> writer;

	private int isEnabled;

	/// <summary>
	/// Initializes a new instance of the <see cref="WorkQueue"/> class.
	/// </summary>
	public WorkQueue()
	{
		var options = new UnboundedChannelOptions
		{
			SingleReader = false,
			SingleWriter = false,
			AllowSynchronousContinuations = false,
		};

		this.queue = Channel.CreateUnbounded<WorkItem>(options);
		this.reader = this.queue.Reader;
		this.writer = this.queue.Writer;
	}

	/// <summary>
	/// Gets or sets a value indicating whether the reader is enabled.
	/// </summary>
	public bool Enabled
	{
		get => Volatile.Read(ref this.isEnabled) != 0;
		set => Interlocked.Exchange(ref this.isEnabled, value ? 1 : 0);
	}

	/// <summary>
	/// Gets a value indicating whether the queue is empty.
	/// </summary>
	public bool IsEmpty => !this.reader.CanPeek || !this.reader.TryPeek(out _);

	/// <summary>
	/// Enqueue a work item asynchronously.
	/// </summary>
	/// <param name="action">
	/// The action to enqueue.
	/// </param>
	/// <returns>
	/// True if the item was enqueued successfully; otherwise, false.
	/// </returns>
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public async Task<bool> Enqueue(Action action)
	{
		ArgumentNullException.ThrowIfNull(action);

		if (!this.Enabled)
			return false;

		var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		if (this.writer.TryWrite(new WorkItem(action, tcs)))
		{
			try
			{
				await tcs.Task.ConfigureAwait(false);
				return true;
			}
			catch (OperationCanceledException)
			{
				return false;
			}
			catch (Exception)
			{
				throw;
			}
		}

		return false;
	}

	/// <summary>
	/// Executes the action asynchronously immediately if the queue
	/// is disabled, otherwise enqueues it asynchronously to be processed later.
	/// </summary>
	/// <param name="action">
	/// The action to enqueue.
	/// </param>
	/// <remarks>
	/// This method does not wait for the action to complete.
	/// If you want to wait for completion, use <see cref="Enqueue(Action)"/> instead.
	/// </remarks>
	public void EnqueueOrDo(Action action)
	{
		if (this.Enabled)
		{
			_ = this.Enqueue(action);
		}
		else
		{
			action();
		}
	}

	/// <summary>
	/// Executes the action synchronously immediately if the queue
	/// is disabled, otherwise enqueues it to be processed later and waits for completion.
	/// </summary>
	/// <param name="action">
	/// The action to enqueue.
	/// </param>
	public void EnqueueAndWaitOrDo(Action action)
	{
		if (this.Enabled)
		{
			var task = this.Enqueue(action);
			task.Wait();
		}
		else
		{
			action();
		}
	}

	/// <summary>
	/// Process all pending work items in the queue.
	/// </summary>
	public void ProcessPending()
	{
		if (!this.Enabled)
			return;

		var reader = this.reader;

		// Drain the queue
		while (this.Enabled && reader.TryRead(out var item))
		{
			try
			{
				item.Action();
				item.Tcs?.TrySetResult(); // Notify the waiting thread (if any)
			}
			catch (Exception ex)
			{
				// Capture the exception and rethrow it to the waiting thread (if any).
				if (item.Tcs != null)
					item.Tcs.TrySetException(ex);
				else
					throw;
			}
		}
	}

	/// <summary>
	/// Process pending work items within a specific time budget.
	/// </summary>
	/// <param name="budget">
	/// The maximum time allowed for processing.
	/// </param>
	/// <returns>
	/// True if there are still items remaining in the queue; otherwise, false.
	/// </returns>
	public bool ProcessPending(TimeSpan budget)
	{
		if (!this.Enabled || this.IsEmpty)
			return false;

		long startTimestamp = Stopwatch.GetTimestamp();
		var reader = this.reader;

		while (this.Enabled && reader.TryRead(out var item))
		{
			try
			{
				item.Action();
				item.Tcs?.TrySetResult();
			}
			catch (Exception ex)
			{
				if (item.Tcs != null)
				{
					item.Tcs.TrySetException(ex);
				}
				else
				{
					Log.Error(ex, "Error in work queue while processing task");
				}
			}

			if (Stopwatch.GetElapsedTime(startTimestamp) > budget)
				return !this.IsEmpty;
		}

		return false; // Queue is fully drained
	}

	/// <summary>
	/// Drains the rest of the queue and cancels any pending tasks.
	/// </summary>
	public void Clear()
	{
		while (this.reader.TryRead(out var item))
		{
			item.Tcs?.TrySetCanceled();
		}
	}

	private readonly struct WorkItem(Action action, TaskCompletionSource? tcs = null)
	{
		public readonly Action Action = action;
		public readonly TaskCompletionSource? Tcs = tcs;
	}
}
