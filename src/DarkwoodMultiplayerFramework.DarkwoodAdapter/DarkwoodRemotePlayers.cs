using System;
using System.Collections.Generic;
using DarkwoodMultiplayerFramework.Protocol;
using DarkwoodMultiplayerFramework.Core;
using UnityEngine;

namespace DarkwoodMultiplayerFramework.DarkwoodAdapter;

public sealed class DarkwoodRemotePlayers
{
    private sealed class Avatar
    {
        public GameObject Root=null!; public Vector3 Target; public Quaternion Rotation; public tk2dSpriteAnimator? Torso; public tk2dSpriteAnimator? Legs; public uint Sequence; public float LastSeen; public byte Flags;
    }
    private readonly Dictionary<int,Avatar> avatars=new Dictionary<int,Avatar>();
    public Action<string>? Logger {get;set;}
    public void Apply(PlayerPoseMessage pose,int localId)
    {
        if(pose.PlayerId==localId||pose.Scene!=UnityEngine.SceneManagement.SceneManager.GetActiveScene().name)return;
        var player=Player.Instance;
        if(player==null)return;
        if(!avatars.TryGetValue(pose.PlayerId,out var avatar))
        {
            // 创建失败时打日志且不登记，下一帧重试；避免异常路径下的重复创建。
            try { avatar = Create(pose.PlayerId, player); avatars[pose.PlayerId] = avatar; }
            catch (Exception error) { Logger?.Invoke($"远端模型创建失败：玩家 {pose.PlayerId}：{error.Message}"); return; }
        }
        if (pose.Sequence <= avatar.Sequence) return;
        avatar.Sequence = pose.Sequence;
        avatar.Flags = pose.Flags;
        avatar.Target = new Vector3(pose.X, pose.Y, pose.Z);
        avatar.Rotation = new Quaternion(pose.Qx, pose.Qy, pose.Qz, pose.Qw);
        avatar.LastSeen = Time.unscaledTime;
        avatar.Root.SetActive(true);
        if ((pose.Flags & PlayerPoseFlags.Downed) != 0)
        {
            avatar.Root.transform.position = avatar.Target;
            if (avatar.Torso != null && avatar.Torso.Library != null && avatar.Torso.Library.GetClipByName("Sleep") != null)
                ApplyClip(avatar.Torso, "Sleep", 0);
            return;
        }
        ApplyClip(avatar.Torso,pose.TorsoClip,pose.TorsoFrame);
        ApplyClip(avatar.Legs,pose.LegsClip,(pose.Flags&3)==0?0:pose.LegsFrame);
    }
    internal bool TryObserve(int peer, out Transform target, out byte flags, out float age)
    {
        target = null!; flags = 0; age = float.PositiveInfinity;
        if (!avatars.TryGetValue(peer, out var a) || a.Root == null || !a.Root.activeInHierarchy) return false;
        target = a.Root.transform;
        flags = a.Flags;
        age = Time.unscaledTime - a.LastSeen;
        return age <= 1.5f;
    }

    internal int NearestDowned(Vector3 origin)
    {
        var nearest = -1;
        var best = RescueHold.Range * RescueHold.Range;
        foreach (var peer in avatars.Keys)
        {
            if (!TryObserve(peer, out var avatar, out var flags, out _) || (flags & PlayerPoseFlags.Downed) == 0) continue;
            var delta = avatar.position - origin;
            var distance = delta.x * delta.x + delta.z * delta.z;
            if (distance < best || (distance == best && (nearest < 0 || peer < nearest)))
            {
                best = distance;
                nearest = peer;
            }
        }
        return nearest;
    }

    public bool TryGetPosition(int playerId,out Vector3 position)
    {
        if(avatars.TryGetValue(playerId,out var avatar)){position=avatar.Root.transform.position;return true;}
        position=Vector3.zero;return false;
    }
    public void Tick(){var remove=new List<int>();foreach(var pair in avatars){var a=pair.Value;var t=1f-Mathf.Exp(-14f*Time.unscaledDeltaTime);a.Root.transform.position=Vector3.Lerp(a.Root.transform.position,a.Target,t);a.Root.transform.rotation=Quaternion.Slerp(a.Root.transform.rotation,a.Rotation,t);if(Time.unscaledTime-a.LastSeen>10f)remove.Add(pair.Key);}foreach(var id in remove){UnityEngine.Object.Destroy(avatars[id].Root);avatars.Remove(id);}}
    public void Clear(){foreach(var a in avatars.Values)if(a.Root!=null)UnityEngine.Object.Destroy(a.Root);avatars.Clear();}
    public void Remove(int playerId){if(!avatars.TryGetValue(playerId,out var avatar))return;if(avatar.Root!=null)UnityEngine.Object.Destroy(avatar.Root);avatars.Remove(playerId);}
    private Avatar Create(int id,Player player)
    {
        var root = new GameObject("RemotePlayer_" + id);
        root.SetActive(false);
        try
        {
            UnityEngine.Object.DontDestroyOnLoad(root);
            root.transform.position = player.transform.position;
            root.transform.rotation = player.transform.rotation;
            root.layer = player.torsoAnimator != null ? player.torsoAnimator.gameObject.layer : player.gameObject.layer;
            var avatar = new Avatar { Root = root, Target = root.transform.position, Rotation = root.transform.rotation, LastSeen = Time.unscaledTime };
            if (player.torsoAnimator != null)
                avatar.Torso = CloneVisual(player.torsoAnimator.gameObject, player.transform, root.transform, "Torso");
            if (player.legs != null)
                avatar.Legs = CloneVisual(player.legs, player.transform, root.transform, "Legs");
            var detachedMeshes = DetachLightMeshes(root);
            root.SetActive(true);
            Logger?.Invoke($"远端模型已创建：玩家 {id}，渲染器 {root.GetComponentsInChildren<Renderer>(true).Length}，动画器 {root.GetComponentsInChildren<tk2dSpriteAnimator>(true).Length}，层级 {root.layer}，已分离灯光网格 {detachedMeshes}。");
            return avatar;
        }
        catch
        {
            UnityEngine.Object.Destroy(root);
            throw;
        }
    }

    private static tk2dSpriteAnimator? CloneVisual(GameObject source, Transform playerRoot, Transform remoteRoot, string name)
    {
        // The parent is inactive during Instantiate, so copied gameplay scripts never get OnEnable.
        var clone = UnityEngine.Object.Instantiate(source, remoteRoot, false);
        clone.name = name;
        clone.transform.localPosition = playerRoot.InverseTransformPoint(source.transform.position);
        clone.transform.localRotation = Quaternion.Inverse(playerRoot.rotation) * source.transform.rotation;
        clone.transform.localScale = DivideScale(source.transform.lossyScale, remoteRoot.lossyScale);
        SetLayerRecursive(clone, source.layer);
        Sanitize(clone);
        CopyRendererState(source, clone);
        clone.SetActive(true);
        return clone.GetComponentInChildren<tk2dSpriteAnimator>(true);
    }
    private static int DetachLightMeshes(GameObject root)
    {
        // Instantiate shares Mesh references. Even disabled Light2D components destroy
        // their _mesh in OnDestroy, which would invalidate the local player's light.
        var count = 0;
        foreach (var light in root.GetComponentsInChildren<Light2D>(true))
        {
            if (light._mesh != null) count++;
            light._mesh = null;
            var filter = light.GetComponent<MeshFilter>();
            if (filter != null) filter.sharedMesh = null;
            var renderer = light.GetComponent<MeshRenderer>();
            if (renderer != null) renderer.enabled = false;
        }
        return count;
    }

    private static void Sanitize(GameObject go){foreach(var c in go.GetComponentsInChildren<Collider>(true))c.enabled=false;foreach(var r in go.GetComponentsInChildren<Rigidbody>(true)){r.isKinematic=true;r.detectCollisions=false;}foreach(var a in go.GetComponentsInChildren<AudioSource>(true))a.enabled=false;foreach(var l in go.GetComponentsInChildren<Light>(true))l.enabled=false;foreach(var behaviour in go.GetComponentsInChildren<MonoBehaviour>(true))behaviour.enabled=behaviour.GetType().Name.StartsWith("tk2d",StringComparison.Ordinal);foreach(var renderer in go.GetComponentsInChildren<Renderer>(true))renderer.enabled=!IsExcludedVisual(renderer.gameObject);}
    private static void CopyRendererState(GameObject source,GameObject clone){var from=source.GetComponentsInChildren<Renderer>(true);var to=clone.GetComponentsInChildren<Renderer>(true);for(var i=0;i<Math.Min(from.Length,to.Length);i++){if(IsExcludedVisual(from[i].gameObject)||IsExcludedVisual(to[i].gameObject)){to[i].enabled=false;continue;}to[i].sharedMaterials=from[i].sharedMaterials;to[i].sortingLayerID=from[i].sortingLayerID;to[i].sortingOrder=from[i].sortingOrder;var properties=new MaterialPropertyBlock();from[i].GetPropertyBlock(properties);to[i].SetPropertyBlock(properties);to[i].enabled=from[i].enabled;}}
    private static bool IsExcludedVisual(GameObject go){var value=go.name.ToLowerInvariant();return value.Contains("shadow")||value.Contains("mask")||value.Contains("dark")||value.Contains("light")||value.Contains("fog")||value.Contains("effect")||value.Contains("glow")||value.Contains("flash")||value.Contains("aim");}
    private static void ApplyClip(tk2dSpriteAnimator? animator, string clip, int frame)
    {
        if (animator == null || string.IsNullOrEmpty(clip)) return;
        var library = animator.Library;
        var animation = library != null ? library.GetClipByName(clip) : null;
        if (animation == null && Player.Instance != null && Player.Instance.torsoAnimator != null &&
            animator.gameObject.name == "Torso")
        {
            // The game can switch the local library after creating a remote avatar,
            // for example when getting up in the home dream.
            var current = Player.Instance.torsoAnimator.Library;
            animation = current != null ? current.GetClipByName(clip) : null;
            if (animation != null) animator.Library = current;
        }
        if (animation == null || animation.frames == null || animation.frames.Length == 0) return;
        frame = Mathf.Clamp(frame, 0, animation.frames.Length - 1);
        if (animator.CurrentClip != animation) animator.PlayFromFrame(clip, frame);
        animator.SetFrame(frame, false);
        animator.Stop();
    }
    private static void SetLayerRecursive(GameObject go,int layer){go.layer=layer;foreach(Transform child in go.transform)SetLayerRecursive(child.gameObject,layer);}
    private static Vector3 DivideScale(Vector3 value,Vector3 divisor)=>new Vector3(Mathf.Abs(divisor.x)>.0001f?value.x/divisor.x:value.x,Mathf.Abs(divisor.y)>.0001f?value.y/divisor.y:value.y,Mathf.Abs(divisor.z)>.0001f?value.z/divisor.z:value.z);
}
