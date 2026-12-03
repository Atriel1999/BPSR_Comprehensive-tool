using System;
using System.Collections.Generic;
using System.Reflection;
using Stellar.Abstractions.Domain;
using Stellar.Abstractions.Services;

namespace Stellar.EliteTarget;

internal sealed class GameApi
{
	private sealed class MyPos
	{
		public bool HasT;

		public bool HasR;

		public Position3D T;

		public Position3D R;
	}

	private const int AttrId = 10;

	private const int AttrHp = 11310;

	private const int AttrMaxHp = 11320;

	private const int CampHostile = 1;

	private const int CampNeutral = 2;

	private readonly IPluginServices _s;

	private bool _resolved;

	private PropertyInfo? _mgrInstance;

	private MethodInfo? _getEntity;

	private Func<object, object?>? _monsterDict;

	private Func<object, object?>? _bossDict;

	private MethodInfo? _getAttrLong;

	private object? _attrId;

	private object? _attrHp;

	private object? _attrMaxHp;

	private PropertyInfo? _isBoss;

	private PropertyInfo? _isElite;

	private PropertyInfo? _baseId;

	private PropertyInfo? _model;

	private PropertyInfo? _goComp;

	private PropertyInfo? _goPos;

	private bool _goPosResolved;

	private FieldInfo? _entRow;

	private Type? _entRowType;

	private PropertyInfo? _entRowId;

	private FieldInfo? _entRowBase;

	private MethodInfo? _monGetTable;

	private MethodInfo? _monTryGet;

	private PropertyInfo? _monName;

	private object? _monTable;

	private MethodInfo? _camp;

	private Type? _zworld;

	private PropertyInfo? _zworldInstance;

	private PropertyInfo? _lockUuid;

	private Type? _targetCompType;

	private MethodInfo? _getComponentGeneric;

	private MethodInfo? _getTargetComp;

	private MethodInfo? _forceSetTarget;

	private MethodInfo? _lockOrCancel;

	private MethodInfo? _cancelLock;

	private readonly Dictionary<int, string> _nameCache = new Dictionary<int, string>();

	private readonly HashSet<long> _seen = new HashSet<long>();

	public bool Ok { get; private set; }

	public bool CanTarget { get; private set; }

	public string Problem { get; private set; } = "";

	public GameApi(IPluginServices services)
	{
		_s = services;
	}

	public bool Ensure()
	{
		if (_resolved)
		{
			return Ok;
		}
		_resolved = true;
		try
		{
			Type type = StellarInterop.FindType("Panda.ZGame.ZEntityMgr");
			Type type2 = StellarInterop.FindType("Panda.ZGame.ZEntity");
			Type type3 = StellarInterop.FindType("Zproto.EAttrType");
			if (type == null || type2 == null || type3 == null)
			{
				Problem = "게임 타입을 찾지 못함";
				return false;
			}
			_mgrInstance = type.GetProperty("Instance", BindingFlags.Static | BindingFlags.Public | BindingFlags.FlattenHierarchy);
			MethodInfo[] methods = type.GetMethods(BindingFlags.Instance | BindingFlags.Public);
			foreach (MethodInfo methodInfo in methods)
			{
				ParameterInfo[] parameters = methodInfo.GetParameters();
				if (methodInfo.Name == "GetEntity" && parameters.Length == 1 && parameters[0].ParameterType == typeof(long))
				{
					_getEntity = methodInfo;
					break;
				}
			}
			_monsterDict = Member(type, "MonsterDict", "monsterDict_");
			_bossDict = Member(type, "BossDict", "bossDict_");
			methods = type2.GetMethods(BindingFlags.Instance | BindingFlags.Public);
			foreach (MethodInfo methodInfo2 in methods)
			{
				if (!(methodInfo2.Name != "GetAttr") && methodInfo2.IsGenericMethodDefinition)
				{
					ParameterInfo[] parameters2 = methodInfo2.GetParameters();
					if (parameters2.Length == 2 && parameters2[0].ParameterType == type3 && parameters2[1].ParameterType == typeof(bool))
					{
						_getAttrLong = methodInfo2.MakeGenericMethod(typeof(long));
						break;
					}
				}
			}
			_attrId = Enum.ToObject(type3, 10);
			_attrHp = Enum.ToObject(type3, 11310);
			_attrMaxHp = Enum.ToObject(type3, 11320);
			_isBoss = type2.GetProperty("IsBoss", BindingFlags.Instance | BindingFlags.Public);
			_isElite = type2.GetProperty("IsElite", BindingFlags.Instance | BindingFlags.Public);
			_baseId = type2.GetProperty("BaseId", BindingFlags.Instance | BindingFlags.Public);
			_entRow = type2.GetField("entRow_", BindingFlags.Instance | BindingFlags.NonPublic);
			_model = type2.GetProperty("Model", BindingFlags.Instance | BindingFlags.Public);
			Type type4 = StellarInterop.FindType("Panda.ZGame.ZModel");
			if (type4 != null)
			{
				_goComp = type4.GetProperty("ModelGoComp", BindingFlags.Instance | BindingFlags.Public);
			}
			Type type5 = StellarInterop.FindType("Bokura.MonsterTableBase");
			if (type5 != null)
			{
				methods = type5.GetMethods(BindingFlags.Static | BindingFlags.Public);
				foreach (MethodInfo methodInfo3 in methods)
				{
					ParameterInfo[] parameters3 = methodInfo3.GetParameters();
					if (methodInfo3.Name == "GetTable" && parameters3.Length == 1 && parameters3[0].ParameterType == typeof(bool))
					{
						_monGetTable = methodInfo3;
						break;
					}
				}
				_monName = type5.GetProperty("Name", BindingFlags.Instance | BindingFlags.Public);
			}
			Type type6 = StellarInterop.FindType("Panda.ZGame.EntityAttrExtensions");
			if (type6 != null)
			{
				methods = type6.GetMethods(BindingFlags.Static | BindingFlags.Public);
				foreach (MethodInfo methodInfo4 in methods)
				{
					if (methodInfo4.Name == "GetCampWithPlayer" && methodInfo4.GetParameters().Length == 1)
					{
						_camp = methodInfo4;
						break;
					}
				}
			}
			_zworld = StellarInterop.FindType("Panda.ZGame.ZWorld");
			if (_zworld != null)
			{
				_zworldInstance = _zworld.GetProperty("Instance", BindingFlags.Static | BindingFlags.Public | BindingFlags.FlattenHierarchy);
				_lockUuid = _zworld.GetProperty("LockTargetUuid", BindingFlags.Instance | BindingFlags.Public);
			}
			_targetCompType = StellarInterop.FindType("Panda.ZGame.TargetComp");
			if (_targetCompType != null)
			{
				methods = _targetCompType.GetMethods(BindingFlags.Instance | BindingFlags.Public);
				foreach (MethodInfo methodInfo5 in methods)
				{
					ParameterInfo[] parameters4 = methodInfo5.GetParameters();
					if (methodInfo5.Name == "ForceSetTarget" && parameters4.Length == 1 && parameters4[0].ParameterType == typeof(long))
					{
						_forceSetTarget = methodInfo5;
					}
					else if (methodInfo5.Name == "LockTargetOrCancel" && parameters4.Length == 0)
					{
						_lockOrCancel = methodInfo5;
					}
					else if (methodInfo5.Name == "CancelLock" && parameters4.Length == 0)
					{
						_cancelLock = methodInfo5;
					}
				}
			}
			Type type7 = type2;
			while (type7 != null && _getComponentGeneric == null)
			{
				methods = type7.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
				foreach (MethodInfo methodInfo6 in methods)
				{
					if (methodInfo6.Name == "GetComponent" && methodInfo6.IsGenericMethodDefinition && methodInfo6.GetParameters().Length == 0)
					{
						_getComponentGeneric = methodInfo6;
						break;
					}
				}
				type7 = type7.BaseType;
			}
			if (_getComponentGeneric != null && _targetCompType != null)
			{
				_getTargetComp = _getComponentGeneric.MakeGenericMethod(_targetCompType);
			}
			Ok = _mgrInstance != null && _getEntity != null && _getAttrLong != null && _monsterDict != null;
			CanTarget = _getTargetComp != null && _forceSetTarget != null && _lockOrCancel != null && _cancelLock != null;
			if (!Ok)
			{
				Problem = $"몬스터 목록 API 없음 (getEntity={_getEntity != null} getAttr={_getAttrLong != null} dict={_monsterDict != null})";
			}
			else if (!CanTarget)
			{
				Problem = "타겟 지정 API를 찾지 못함 (목록만 동작)";
			}
			_s.Log.Info($"[EliteTarget] api ok={Ok} target={CanTarget} camp={_camp != null} names={_monGetTable != null}");
			return Ok;
		}
		catch (Exception ex)
		{
			Problem = "API 확인 중 오류: " + ex.Message;
			_s.Log.Warning("[EliteTarget] " + Problem);
			return false;
		}
	}

	private static Func<object, object?>? Member(Type t, string prop, string field)
	{
		MethodInfo g = t.GetProperty(prop, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetGetMethod(nonPublic: true) ?? t.GetMethod("get_" + prop, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
		if (g != null)
		{
			return (object o) => g.Invoke(o, null);
		}
		FieldInfo f = t.GetField(field, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
		if (f != null)
		{
			return (object o) => f.GetValue(o);
		}
		return null;
	}

	private object? Manager()
	{
		try
		{
			return _mgrInstance?.GetValue(null) ?? StellarInterop.GetSingleton(_mgrInstance?.DeclaringType);
		}
		catch
		{
			return null;
		}
	}

	public bool TryMyModelPos(out float x, out float y, out float z)
	{
		x = (y = (z = 0f));
		try
		{
			if (!Ensure())
			{
				return false;
			}
			object obj = Manager();
			EntityId localEntityId = _s.CombatSnapshot.LocalEntityId;
			if (obj == null || localEntityId.IsNone)
			{
				return false;
			}
			object obj2 = Entity(obj, localEntityId.Value);
			return obj2 != null && TryReflectPos(obj2, out x, out y, out z);
		}
		catch
		{
			return false;
		}
	}

	private MethodInfo? _getAuto;

	private bool _autoLooked;

	// 내 캐릭터 자동전투 상태: 1 켜짐, 0 꺼짐, -1 모름 (EntityAttrExtensions.GetIsAutoBattle)
	public int AutoBattle()
	{
		try
		{
			if (!Ensure())
			{
				return -1;
			}
			if (!_autoLooked)
			{
				_autoLooked = true;
				Type? t = StellarInterop.FindType("Panda.ZGame.EntityAttrExtensions");
				if (t != null)
				{
					foreach (MethodInfo m in t.GetMethods(BindingFlags.Static | BindingFlags.Public))
					{
						if (m.Name == "GetIsAutoBattle" && m.GetParameters().Length == 1)
						{
							_getAuto = m;
							break;
						}
					}
				}
			}
			if (_getAuto == null)
			{
				return -1;
			}
			object? mgr = Manager();
			EntityId me = _s.CombatSnapshot.LocalEntityId;
			if (mgr == null || me.IsNone)
			{
				return -1;
			}
			object? ent = Entity(mgr, me.Value);
			if (ent == null)
			{
				return -1;
			}
			return ((bool)_getAuto.Invoke(null, new object[1] { ent })!) ? 1 : 0;
		}
		catch
		{
			return -1;
		}
	}

	// Same as pressing H (verified 12-03 on the official client via MemProbe):
	// PlayerInputController.Instance.processAutoBattlePress(new InputActionEventArgs(71, null, ButtonJustPressed)).
	// It toggles, so call it only when AutoBattle() says off.
	public string PressAutoBattle()
	{
		try
		{
			Type? pic = StellarInterop.FindType("Panda.ZInput.PlayerInputController");
			if (pic == null)
			{
				return "no PlayerInputController";
			}
			object? inst = pic.GetProperty("Instance", BindingFlags.Static | BindingFlags.Public | BindingFlags.FlattenHierarchy)?.GetValue(null) ?? StellarInterop.GetSingleton(pic);
			if (inst == null)
			{
				return "no instance";
			}
			MethodInfo? m = null;
			foreach (MethodInfo x in pic.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
			{
				if (x.Name == "processAutoBattlePress")
				{
					m = x;
					break;
				}
			}
			if (m == null)
			{
				return "no processAutoBattlePress";
			}
			ConstructorInfo? ctor = null;
			foreach (ConstructorInfo c in m.GetParameters()[0].ParameterType.GetConstructors())
			{
				if (c.GetParameters().Length == 3)
				{
					ctor = c;
					break;
				}
			}
			if (ctor == null)
			{
				return "no args ctor";
			}
			object ev = Enum.Parse(ctor.GetParameters()[2].ParameterType, "ButtonJustPressed");
			object arg = ctor.Invoke(new object?[3] { 71, null, ev });
			m.Invoke(inst, new object[1] { arg });
			return "ok";
		}
		catch (Exception ex)
		{
			return "err " + (ex.InnerException?.Message ?? ex.Message);
		}
	}

	// 아무 엔티티(상자 등) 위치
	public bool TryEntityPos(long uuid, out float x, out float y, out float z)
	{
		x = (y = (z = 0f));
		try
		{
			if (_s.EntityTransforms.TryGetTransform(new EntityId(uuid), out var p, out var _))
			{
				x = p.X;
				y = p.Y;
				z = p.Z;
				return true;
			}
		}
		catch
		{
		}
		try
		{
			if (!Ensure())
			{
				return false;
			}
			object? mgr = Manager();
			object? ent = (mgr == null) ? null : Entity(mgr, uuid);
			return ent != null && TryReflectPos(ent, out x, out y, out z);
		}
		catch
		{
			return false;
		}
	}

	private object? Entity(object mgr, long uuid)
	{
		try
		{
			return _getEntity.Invoke(mgr, new object[1] { uuid });
		}
		catch
		{
			return null;
		}
	}

	private long Attr(object ent, object? box)
	{
		if (box == null || _getAttrLong == null)
		{
			return 0L;
		}
		try
		{
			return Convert.ToInt64(_getAttrLong.Invoke(ent, new object[2] { box, true }));
		}
		catch
		{
			return 0L;
		}
	}

	private static bool Bool(object ent, PropertyInfo? p)
	{
		try
		{
			bool flag = default(bool);
			int num;
			if (p != null)
			{
				object value = p.GetValue(ent);
				if (value is bool)
				{
					flag = (bool)value;
					num = 1;
				}
				else
				{
					num = 0;
				}
			}
			else
			{
				num = 0;
			}
			return (byte)((uint)num & (flag ? 1u : 0u)) != 0;
		}
		catch
		{
			return false;
		}
	}

	public void Scan(List<Mob> output, bool onlyEliteBoss, float maxDistance, out int candidates)
	{
		output.Clear();
		candidates = 0;
		if (!Ensure())
		{
			return;
		}
		object obj = Manager();
		if (obj == null)
		{
			return;
		}
		EntityId localEntityId = _s.CombatSnapshot.LocalEntityId;
		if (!localEntityId.IsNone)
		{
			MyPos myPos = new MyPos();
			myPos.HasT = _s.EntityTransforms.TryGetTransform(localEntityId, out myPos.T, out var _);
			object obj2 = Entity(obj, localEntityId.Value);
			if (obj2 != null && TryReflectPos(obj2, out var x, out var y, out var z))
			{
				myPos.R = new Position3D(x, y, z);
				myPos.HasR = true;
			}
			_seen.Clear();
			candidates += Walk(obj, _bossDict, localEntityId.Value, myPos, onlyEliteBoss, maxDistance, output);
			candidates += Walk(obj, _monsterDict, localEntityId.Value, myPos, onlyEliteBoss, maxDistance, output);
		}
	}

	private static float Dist(Position3D a, float x, float y, float z)
	{
		float num = x - a.X;
		float num2 = y - a.Y;
		float num3 = z - a.Z;
		return (float)Math.Sqrt(num * num + num2 * num2 + num3 * num3);
	}

	private int Walk(object mgr, Func<object, object?>? reader, long myUuid, MyPos my, bool onlyEliteBoss, float maxDistance, List<Mob> output)
	{
		if (reader == null)
		{
			return 0;
		}
		object obj;
		try
		{
			obj = reader(mgr);
		}
		catch
		{
			return 0;
		}
		if (obj == null)
		{
			return 0;
		}
		object obj3;
		try
		{
			obj3 = obj.GetType().GetProperty("Keys", BindingFlags.Instance | BindingFlags.Public)?.GetValue(obj);
		}
		catch
		{
			return 0;
		}
		if (obj3 == null)
		{
			return 0;
		}
		int num = 0;
		foreach (object item in Enumerate(obj3))
		{
			num++;
			long num2;
			try
			{
				num2 = Convert.ToInt64(item);
			}
			catch
			{
				continue;
			}
			if (num2 == 0L || num2 == myUuid || ((num2 >> 6) & 0x1F) != 1 || !_seen.Add(num2))
			{
				continue;
			}
			object obj6 = Entity(mgr, num2);
			if (obj6 == null)
			{
				continue;
			}
			string text = (Bool(obj6, _isBoss) ? "보스" : (Bool(obj6, _isElite) ? "엘리트" : "일반"));
			if ((onlyEliteBoss && text == "일반") || !Hostile(obj6))
			{
				continue;
			}
			float x = 0f;
			float y = 0f;
			float z = 0f;
			float num3 = -1f;
			bool flag = false;
			if (my.HasT)
			{
				try
				{
					if (_s.EntityTransforms.TryGetTransform(new EntityId(num2), out var position, out var _))
					{
						x = position.X;
						y = position.Y;
						z = position.Z;
						num3 = Dist(my.T, x, y, z);
						flag = true;
					}
				}
				catch
				{
				}
			}
			if (!flag && my.HasR && TryReflectPos(obj6, out x, out y, out z))
			{
				num3 = Dist(my.R, x, y, z);
				flag = true;
			}
			if (!(maxDistance > 0f) || (!(num3 < 0f) && !(num3 > maxDistance)))
			{
				long num4 = Attr(obj6, _attrHp);
				long num5 = Attr(obj6, _attrMaxHp);
				if (num4 > 0 && num5 > 0)
				{
					int num6 = ConfigId(obj6);
					output.Add(new Mob(num2, num6, Name(obj6, num6), text, num4, num5, num3, x, y, z));
				}
			}
		}
		return num;
	}

	private bool Hostile(object ent)
	{
		if (_camp == null)
		{
			return true;
		}
		try
		{
			object obj = _camp.Invoke(null, new object[1] { ent });
			int num = ((obj != null) ? Convert.ToInt32(obj) : 0);
			return num == 0 || num == 1 || num == 2;
		}
		catch
		{
			return true;
		}
	}

	private int ConfigId(object ent)
	{
		try
		{
			object obj = _entRow?.GetValue(ent);
			if (obj != null)
			{
				EnsureRow(obj.GetType());
				if (_entRowId?.GetValue(obj) is int num && num > 0)
				{
					return num;
				}
			}
		}
		catch
		{
		}
		try
		{
			if (_baseId?.GetValue(ent) is int num2 && num2 > 0)
			{
				return num2;
			}
		}
		catch
		{
		}
		return (int)Attr(ent, _attrId);
	}

	private void EnsureRow(Type t)
	{
		if (!(t == _entRowType))
		{
			_entRowType = t;
			_entRowId = t.GetProperty("Id", BindingFlags.Instance | BindingFlags.Public);
			_entRowBase = t.GetField("_base", BindingFlags.Instance | BindingFlags.NonPublic);
		}
	}

	private string Name(object ent, int cfg)
	{
		if (cfg > 0 && _nameCache.TryGetValue(cfg, out string value))
		{
			return value;
		}
		string text = "";
		try
		{
			object obj = _entRow?.GetValue(ent);
			if (obj != null)
			{
				EnsureRow(obj.GetType());
				object obj2 = _entRowBase?.GetValue(obj);
				if (obj2 != null && _monName?.GetValue(obj2) is string text2)
				{
					text = text2;
				}
			}
		}
		catch
		{
		}
		if (string.IsNullOrEmpty(text) && cfg > 0)
		{
			text = TableName(cfg);
		}
		if (string.IsNullOrEmpty(text))
		{
			text = ((cfg > 0) ? $"#{cfg}" : "(이름 없음)");
		}
		if (cfg > 0)
		{
			_nameCache[cfg] = text;
		}
		return text;
	}

	private string TableName(int cfg)
	{
		if (_monGetTable == null || _monName == null)
		{
			return "";
		}
		try
		{
			if (_monTable == null)
			{
				_monTable = _monGetTable.Invoke(null, new object[1] { false });
			}
			if (_monTable == null)
			{
				return "";
			}
			if (_monTryGet == null)
			{
				MethodInfo[] methods = _monTable.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public);
				foreach (MethodInfo methodInfo in methods)
				{
					if (methodInfo.Name == "TryGetValue" && methodInfo.GetParameters().Length == 3)
					{
						_monTryGet = methodInfo;
						break;
					}
				}
			}
			if (_monTryGet == null)
			{
				return "";
			}
			object[] array = new object[3] { cfg, null, false };
			object obj = _monTryGet.Invoke(_monTable, array);
			bool flag = default(bool);
			int num;
			if (obj is bool)
			{
				flag = (bool)obj;
				num = 1;
			}
			else
			{
				num = 0;
			}
			if (((uint)num & (flag ? 1u : 0u)) != 0 && array[1] != null && _monName.GetValue(array[1]) is string result)
			{
				return result;
			}
		}
		catch
		{
		}
		return "";
	}

	private bool TryReflectPos(object ent, out float x, out float y, out float z)
	{
		x = (y = (z = 0f));
		if (_model == null || _goComp == null)
		{
			return false;
		}
		try
		{
			object value = _model.GetValue(ent);
			object obj = ((value == null) ? null : _goComp.GetValue(value));
			if (obj == null)
			{
				return false;
			}
			if (!_goPosResolved)
			{
				_goPos = obj.GetType().GetProperty("Position", BindingFlags.Instance | BindingFlags.Public);
				_goPosResolved = true;
			}
			object obj2 = _goPos?.GetValue(obj);
			if (obj2 == null)
			{
				return false;
			}
			Type type = obj2.GetType();
			x = Convert.ToSingle(type.GetField("x")?.GetValue(obj2) ?? ((object)0f));
			y = Convert.ToSingle(type.GetField("y")?.GetValue(obj2) ?? ((object)0f));
			z = Convert.ToSingle(type.GetField("z")?.GetValue(obj2) ?? ((object)0f));
			return true;
		}
		catch
		{
			return false;
		}
	}

	private static IEnumerable<object?> Enumerate(object collection)
	{
		object e;
		MethodInfo next;
		PropertyInfo cur;
		try
		{
			e = collection.GetType().GetMethod("GetEnumerator", BindingFlags.Instance | BindingFlags.Public)?.Invoke(collection, null);
			if (e == null)
			{
				yield break;
			}
			next = e.GetType().GetMethod("MoveNext", BindingFlags.Instance | BindingFlags.Public);
			cur = e.GetType().GetProperty("Current", BindingFlags.Instance | BindingFlags.Public);
		}
		catch
		{
			yield break;
		}
		if (next == null || cur == null)
		{
			yield break;
		}
		bool flag = default(bool);
		while (true)
		{
			object value;
			try
			{
				object obj2 = next.Invoke(e, null);
				int num;
				if (obj2 is bool)
				{
					flag = (bool)obj2;
					num = 1;
				}
				else
				{
					num = 0;
				}
				if (((uint)num & (flag ? 1u : 0u)) == 0)
				{
					break;
				}
				value = cur.GetValue(e);
			}
			catch
			{
				break;
			}
			yield return value;
		}
	}

	public long LockedUuid()
	{
		try
		{
			object obj = _zworldInstance?.GetValue(null) ?? StellarInterop.GetSingleton(_zworld);
			if (obj == null || _lockUuid == null)
			{
				return 0L;
			}
			return Convert.ToInt64(_lockUuid.GetValue(obj) ?? ((object)0L));
		}
		catch
		{
			return 0L;
		}
	}

	public void CancelLock()
	{
		if (!Ensure() || !CanTarget)
		{
			return;
		}
		try
		{
			object obj = Manager();
			EntityId localEntityId = _s.CombatSnapshot.LocalEntityId;
			if (obj != null && !localEntityId.IsNone)
			{
				object obj2 = Entity(obj, localEntityId.Value);
				object obj3 = ((obj2 == null) ? null : _getTargetComp.Invoke(obj2, null));
				if (obj3 != null)
				{
					_cancelLock.Invoke(obj3, null);
				}
			}
		}
		catch
		{
		}
	}

	public bool LockOn(long uuid)
	{
		if (uuid == 0L || !Ensure() || !CanTarget)
		{
			return false;
		}
		try
		{
			long num = LockedUuid();
			if (num == uuid)
			{
				return true;
			}
			object obj = Manager();
			EntityId localEntityId = _s.CombatSnapshot.LocalEntityId;
			if (obj == null || localEntityId.IsNone)
			{
				return false;
			}
			object obj2 = Entity(obj, localEntityId.Value);
			object obj3 = ((obj2 == null) ? null : _getTargetComp.Invoke(obj2, null));
			if (obj3 == null)
			{
				return false;
			}
			if (num != 0L)
			{
				_cancelLock.Invoke(obj3, null);
			}
			_forceSetTarget.Invoke(obj3, new object[1] { uuid });
			_lockOrCancel.Invoke(obj3, null);
			return true;
		}
		catch (Exception ex)
		{
			_s.Log.Warning("[EliteTarget] lock failed: " + (ex.InnerException?.Message ?? ex.Message));
			return false;
		}
	}
}
