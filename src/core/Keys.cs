using System;
using System.Runtime.InteropServices;

namespace Stellar.EliteTarget;

internal static class Keys
{
	private struct KEYBDINPUT
	{
		public ushort wVk;

		public ushort wScan;

		public uint dwFlags;

		public uint time;

		public IntPtr dwExtraInfo;
	}

	private struct MOUSEINPUT
	{
		public int dx;

		public int dy;

		public uint mouseData;

		public uint dwFlags;

		public uint time;

		public IntPtr dwExtraInfo;
	}

	[StructLayout(LayoutKind.Explicit)]
	private struct InputUnion
	{
		[FieldOffset(0)]
		public MOUSEINPUT mi;

		[FieldOffset(0)]
		public KEYBDINPUT ki;
	}

	private struct INPUT
	{
		public uint type;

		public InputUnion u;
	}

	private const ushort VK_F = 70;

	private const ushort SC_F = 33;

	private const uint KEYEVENTF_KEYUP = 2u;

	private const uint KEYEVENTF_SCANCODE = 8u;

	[DllImport("user32.dll", SetLastError = true)]
	private static extern uint SendInput(uint n, INPUT[] inputs, int size);

	[DllImport("user32.dll")]
	private static extern IntPtr GetForegroundWindow();

	[DllImport("user32.dll")]
	private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);

	public static bool GameFocused()
	{
		try
		{
			GetWindowThreadProcessId(GetForegroundWindow(), out var pid);
			return pid == (uint)Environment.ProcessId;
		}
		catch
		{
			return false;
		}
	}

	// 장벽 처리용 키 (가상 키, 스캔 코드)
	public const ushort VK_G = 0x47;

	public const ushort SC_G = 0x22;

	public const ushort VK_E = 0x45;

	public const ushort SC_E = 0x12;

	private static void Send(uint flags)
	{
		Send(VK_F, SC_F, flags);
	}

	private static void Send(ushort vk, ushort sc, uint flags)
	{
		try
		{
			INPUT[] array = new INPUT[1];
			array[0].type = 1u;
			array[0].u.ki = new KEYBDINPUT
			{
				wVk = vk,
				wScan = sc,
				dwFlags = (8 | flags)
			};
			SendInput(1u, array, Marshal.SizeOf<INPUT>());
		}
		catch
		{
		}
	}

	[DllImport("user32.dll")]
	private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

	private const uint WM_KEYDOWN = 0x100;

	private const uint WM_KEYUP = 0x101;

	private static IntPtr GameWindow()
	{
		try
		{
			return System.Diagnostics.Process.GetCurrentProcess().MainWindowHandle;
		}
		catch
		{
			return IntPtr.Zero;
		}
	}

	// 게임 창이 뒤에 있어도 그 창에 직접 키 메시지를 보냄 (게임이 받아 주는지는 실측 필요)
	public static bool PostTap(ushort vk, ushort sc)
	{
		IntPtr hwnd = GameWindow();
		if (hwnd == IntPtr.Zero)
		{
			return false;
		}
		long down = 1L | ((long)sc << 16);
		long up = down | (1L << 30) | (1L << 31);
		bool ok = PostMessage(hwnd, WM_KEYDOWN, (IntPtr)vk, (IntPtr)down);
		System.Threading.Tasks.Task.Run(async delegate
		{
			await System.Threading.Tasks.Task.Delay(80);
			PostMessage(hwnd, WM_KEYUP, (IntPtr)vk, (IntPtr)up);
		});
		return ok;
	}

	// 창이 앞이면 실제 키 입력, 뒤면 창 메시지
	public static string TapAny(ushort vk, ushort sc)
	{
		if (GameFocused())
		{
			Tap(vk, sc);
			return "key";
		}
		return PostTap(vk, sc) ? "post" : "fail";
	}

	// 눌렀다가 약 80ms 뒤에 뗌 (게임이 한 프레임 이상 눌림을 보게)
	public static void Tap(ushort vk, ushort sc)
	{
		Send(vk, sc, 0u);
		System.Threading.Tasks.Task.Run(async delegate
		{
			await System.Threading.Tasks.Task.Delay(80);
			Send(vk, sc, 2u);
		});
	}

	public static void Down()
	{
		Send(0u);
	}

	public static void Up()
	{
		Send(2u);
	}
}
