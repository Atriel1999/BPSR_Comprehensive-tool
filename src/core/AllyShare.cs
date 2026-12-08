using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Stellar.EliteTarget;

/// <summary>
/// WebSocket link to the toolkit's cooldown relay (Cloudflare Worker, source C:/dev_source/bpsr_relay): one room per party, the room
/// name is a hash of the game party id. Text in, text out; the relay passes each message to the others in the room and hands a
/// newcomer everyone's latest one. Runs on a background task; the game thread only queues and drains strings.
/// </summary>
internal sealed class AllyShare : IDisposable
{
	private const string Url = "wss://bpsr-relay.bpsr-relay.workers.dev/room/";

	private readonly ConcurrentQueue<string> _in = new ConcurrentQueue<string>();

	// only the latest state matters: a newer message replaces one not sent yet
	private string? _out;

	private CancellationTokenSource? _cts;

	private string _room = "";

	public volatile bool Connected;

	public volatile string Status = "꺼짐";

	public long Sent;

	public long Received;

	public string Room => _room;

	/// <summary>Keeps a link to this room (reconnects every 5 s while it fails); another room closes the old link first.</summary>
	public void Run(string room)
	{
		if (room == _room && _cts != null)
		{
			return;
		}
		Stop();
		_room = room;
		_cts = new CancellationTokenSource();
		CancellationToken ct = _cts.Token;
		Status = "연결 중";
		Task.Run(() => Loop(room, ct));
	}

	public void Stop()
	{
		try
		{
			_cts?.Cancel();
		}
		catch
		{
		}
		_cts = null;
		_room = "";
		Connected = false;
		Status = "꺼짐";
		_out = null;
	}

	public void Send(string msg)
	{
		_out = msg;
	}

	public bool TryReceive(out string msg)
	{
		return _in.TryDequeue(out msg!);
	}

	private async Task Loop(string room, CancellationToken ct)
	{
		while (!ct.IsCancellationRequested)
		{
			try
			{
				using ClientWebSocket ws = new ClientWebSocket();
				ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(20.0);
				await ws.ConnectAsync(new Uri(Url + room + "?v=1"), ct);
				Connected = true;
				Status = "연결됨";
				Task recv = Receive(ws, ct);
				while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested && !recv.IsCompleted)
				{
					string? m = Interlocked.Exchange(ref _out, null);
					if (m != null)
					{
						await ws.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes(m)), WebSocketMessageType.Text, endOfMessage: true, ct);
						Interlocked.Increment(ref Sent);
					}
					await Task.Delay(50, ct);
				}
				if (!ct.IsCancellationRequested)
				{
					Status = "끊김, 다시 연결 중";
				}
			}
			catch (Exception ex)
			{
				if (!ct.IsCancellationRequested)
				{
					Status = "연결 실패: " + ex.Message;
				}
			}
			Connected = false;
			try
			{
				await Task.Delay(5000, ct);
			}
			catch
			{
			}
		}
	}

	private async Task Receive(ClientWebSocket ws, CancellationToken ct)
	{
		byte[] buf = new byte[8192];
		using MemoryStream ms = new MemoryStream();
		try
		{
			while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
			{
				WebSocketReceiveResult r = await ws.ReceiveAsync(new ArraySegment<byte>(buf), ct);
				if (r.MessageType == WebSocketMessageType.Close)
				{
					break;
				}
				ms.Write(buf, 0, r.Count);
				if (ms.Length > 65536)
				{
					ms.SetLength(0L);
					continue;
				}
				if (r.EndOfMessage)
				{
					string s = Encoding.UTF8.GetString(ms.ToArray());
					ms.SetLength(0L);
					if (s != "pong" && _in.Count < 200)
					{
						_in.Enqueue(s);
						Interlocked.Increment(ref Received);
					}
				}
			}
		}
		catch
		{
		}
	}

	public void Dispose()
	{
		Stop();
	}
}
