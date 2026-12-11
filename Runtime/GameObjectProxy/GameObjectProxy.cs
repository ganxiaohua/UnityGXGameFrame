using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using UnityEngine;

namespace GameFrame.Runtime
{
    public partial class GameObjectProxy : IVersions, IDisposable
    {
        public GameObject gameObject { get; private set; }

        public Transform transform { get; private set; }

        public int Versions { get; private set; }

        public Vector3 LocalPosition
        {
            get => transform.localPosition;
            set => transform.localPosition = value;
        }

        public Vector3 Position
        {
            get => transform.position;
            set => transform.position = value;
        }

        public Quaternion LocalRotation
        {
            get => transform.localRotation;
            set => transform.localRotation = value;
        }

        public Quaternion Rotation
        {
            get => transform.rotation;
            set => transform.rotation = value;
        }

        public Vector3 scale
        {
            get => transform.localScale;
            set => transform.localScale = value;
        }

        public bool Visible
        {
            get => gameObject.activeSelf;
            set => gameObject.SetActive(value);
        }

        public virtual bool AutoLayers { get; set; } = true;

        public object BindingSource { get; private set; }

        public GameObjectState State { get; private set; }

        public Action onBeforeUnbind;
        public Action<GameObjectProxy> onAfterBind;

        protected GameObjectPoolBase bindedGameObject { get; private set; }

        public GameObject BindingTarget => bindedGameObject?.Obj;


        private UnityGameObjectItem unityGameObjectItem;
        private object boundPoolKey;
        private object pendingRequest;
        private string pendingAsset;
        private GameObjectPoolBase pendingModel;

        public virtual void Initialize(object initData = null)
        {
            unityGameObjectItem = UnitGoPool.Instance.Spawn(null);
            gameObject = unityGameObjectItem.gameObject;
            transform = gameObject.transform;

            State = GameObjectState.Unload;
        }

        public void BindFromPrefab(GameObject prefab, Transform parent = null)
        {
            Assert.AreNotEqual(GameObjectState.Destroy, State, $"GameObjectProxy({this}) already destroyed");
            DiscardBinding(pendingRequest);
            if (CheckIdenticalBindingSource(prefab, parent))
                return;

            Versions++;
            BindingSource = prefab;
            var goBase = GameObjectPool.Instance.InstantiateGameObject(prefab, parent);
            goBase.Obj.hideFlags = HideFlags.None;
            BindInternal(goBase, parent);
        }


        public void BindFromPrefab(GameObject prefab)
        {
            BindFromPrefab(prefab, transform.parent);
        }

        public UniTask<bool> BindFromAssetAsync(string asset, Transform parent = null, CancellationToken cancelToken = default)
            => LoadBindingAsync(asset, parent, cancelToken, null);

        /// <summary>为同一批次准备模型，保持当前显示，直到调用 CommitBinding。</summary>
        public UniTask<bool> BindFromAssetAsync(string asset, object bindingRequest)
            => LoadBindingAsync(asset, null, default, bindingRequest ?? throw new ArgumentNullException(nameof(bindingRequest)));

        private async UniTask<bool> LoadBindingAsync(string asset, Transform parent, CancellationToken cancelToken, object request)
        {
            Assert.AreNotEqual(GameObjectState.Destroy, State, $"GameObjectProxy({this}) already destroyed");
            DiscardBinding(pendingRequest);
            if (request == null && CheckIdenticalBindingSource(asset, parent))
                return true;

            int version = ++Versions;
            if (request == null)
            {
                BindingSource = asset;
                State = GameObjectState.Loading;
            }
            else
            {
                BindingSource = boundPoolKey;
                State = BindingTarget ? GameObjectState.Loaded : GameObjectState.Unload;
                pendingRequest = request;
                pendingAsset = asset;
                if (BindingTarget && Equals(boundPoolKey, asset)) return true;
            }

            GameObjectPoolBase model = null;
            try
            {
                var pool = GameObjectPool.Instance;
                var loadParent = request == null ? transform : GameObjectPool.ObjectCacheArea.transform;
                model = await pool.GetAsync(asset, loadParent, cancelToken);
            }
            catch (Exception e)
            {
                if (e is not OperationCanceledException) Debug.LogException(e);
            }

            if (version != Versions || model == null || cancelToken.IsCancellationRequested)
            {
                if (model != null) GameObjectPool.Instance.Release(asset, model);
                if (version == Versions)
                {
                    pendingRequest = null;
                    pendingAsset = null;
                    BindingSource = boundPoolKey;
                    State = BindingTarget ? GameObjectState.Loaded : GameObjectState.Unload;
                }
                return false;
            }

            if (request != null)
            {
                pendingModel = model;
                model.Obj.SetActive(false);
                return version == Versions;
            }

            BindInternal(model, parent);
            return true;
        }

        public bool IsBindingReady(object request) =>
            request != null && ReferenceEquals(request, pendingRequest) &&
            (pendingModel != null || BindingTarget && Equals(boundPoolKey, pendingAsset));

        public void CommitBinding(object request, Transform parent)
        {
            if (!IsBindingReady(request)) throw new InvalidOperationException("The requested binding is not ready.");
            var model = pendingModel;
            var asset = pendingAsset;
            pendingRequest = null;
            pendingAsset = null;
            pendingModel = null;
            if (model == null)
            {
                CheckIdenticalBindingSource(asset, parent);
                return;
            }

            model.SetParent(transform);
            BindingSource = asset;
            BindInternal(model, parent, true);
        }

        public void DiscardBinding(object request)
        {
            if (request == null || !ReferenceEquals(request, pendingRequest)) return;
            Versions++;
            var model = pendingModel;
            var asset = pendingAsset;
            pendingRequest = null;
            pendingAsset = null;
            pendingModel = null;
            if (model != null) GameObjectPool.Instance.Release(asset, model);
        }

        public async UniTask<bool> BindFromAssetAsync(string asset, CancellationToken cancelToken = default)
        {
            return await BindFromAssetAsync(asset, transform.parent, cancelToken);
        }

        public void BindFromAsset(string asset)
        {
            BindFromAssetAsync(asset, transform.parent).Forget();
        }

        public bool BindFromDifferentSource(object source)
        {
            if (BindingSource != source)
            {
                if (source == null)
                    Unbind();
                else if (source is string asset)
                    BindFromAsset(asset);
                else
                    BindFromPrefab((GameObject) source);
                return true;
            }

            return false;
        }

        private bool CheckIdenticalBindingSource(object source, Transform parent)
        {
            if (State == GameObjectState.Loaded && source.Equals(BindingSource))
            {
                SetParentInternal(parent);
                OnAfterBind(BindingTarget);
                onAfterBind?.Invoke(this);
                return true;
            }

            return false;
        }

        private void BindInternal(GameObjectPoolBase go, Transform parent) => BindInternal(go, parent, false);

        private void BindInternal(GameObjectPoolBase go, Transform parent, bool restorePrefab)
        {
            var source = BindingSource;

            Unbind();

            Assert.AreNotEqual(null, go, $"Bind invalid GameObject from source: {source}");

            bindedGameObject = go;
            boundPoolKey = source;
            BindingSource = source;

            BindingTarget.hideFlags = HideFlags.None;

            SetParentInternal(parent);

            var trans = BindingTarget.transform;
            trans.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
            trans.localScale = restorePrefab ? go.Prefab.transform.localScale : Vector3.one;
            if (restorePrefab) go.Obj.SetActive(go.Prefab.activeSelf);

            State = GameObjectState.Loaded;
            OnAfterBind(BindingTarget);
            onAfterBind?.Invoke(this);
#if UNITY_EDITOR
            DebugInspector.Track(this);
#endif
        }

        private void SetParentInternal(Transform parent)
        {
            if (transform.parent != parent)
            {
                transform.SetParent(parent, false);
            }

            if (!AutoLayers)
            {
                gameObject.layer = BindingTarget.layer;
                return;
            }


            if (parent != null && parent.gameObject.layer != gameObject.layer)
            {
                transform.SetLayerRecursive(parent.gameObject.layer);
            }

            if (BindingTarget && BindingTarget.layer != gameObject.layer)
            {
                BindingTarget.transform.SetLayerRecursive(gameObject.layer);
            }
        }

        public bool Unbind()
        {
            Assert.AreNotEqual(GameObjectState.Destroy, State, $"GameObjectProxy({this}) already destroyed");
            if (State == GameObjectState.Unload && pendingRequest == null) return false;
            Versions++;
            DiscardBinding(pendingRequest);
            if (boundPoolKey != null && BindingTarget)
            {
                onBeforeUnbind?.Invoke();
                OnBeforeUnbind();

                GameObjectPool.Instance.Release(boundPoolKey, bindedGameObject);
            }

            bindedGameObject = null;
            boundPoolKey = null;
            BindingSource = null;
            State = GameObjectState.Unload;
            return true;
        }

        protected virtual void OnBeforeUnbind()
        {
        }

        protected virtual void OnAfterBind(GameObject go)
        {
        }


        public void RecycleImmediate()
        {
            OnRequestRecycle();
        }

        public virtual void OnBeforeRecycle()
        {
            DiscardBinding(pendingRequest);
            Versions++;
        }

        protected virtual void OnRequestRecycle()
        {
            Unbind();
        }

        public virtual void Dispose()
        {
            Unbind();
            UnitGoPool.Instance.UnSpawn(unityGameObjectItem);
            gameObject = null;
            transform = null;
            State = GameObjectState.Destroy;
        }
    }
}