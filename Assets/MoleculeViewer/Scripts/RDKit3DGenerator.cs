using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using GraphMolWrap;
using TMPro;
using UnityEngine;

namespace MoleculeViewer
{
    public enum MoleculeOptimization
    {
        Auto,
        None,
        UFF,
        MMFF,
    }
    
    [DisallowMultipleComponent]
    public class RDKit3DGenerator : MonoBehaviour
    {
        private const int MaxInstancesPerDraw = 1023;

        [Header("Chemical Input")]
        [SerializeField] private string smiles = "";

        [Header("Rendering Configurations")]
        [SerializeField]
        private Mesh atomMesh;
        [SerializeField, Min(0.01f)]
        private float coordinateScale = 1f;
        [SerializeField]
        private Transform moleculeRoot;
        public MoleculeOptimization moleculeOptimization = MoleculeOptimization.Auto;

        [SerializeField]
        private GameObject generatingText;

        private Matrix4x4 RootMatrix => moleculeRoot ? moleculeRoot.localToWorldMatrix : Matrix4x4.identity;

        [SerializeField]
        private Transform invalidSMILES;
        
        [SerializeField]
        private float atomScale = 1f;

        private readonly List<AtomRenderData> cachedAtomsData = new();

        public TextMeshProUGUI formulaText;
        
        [Header("Element Styling")]
        [SerializeField] private MaterialList materialsList;

        private sealed class ElementRenderGroup
        {
            public readonly List<Matrix4x4> Matrices = new();
            public readonly MaterialPropertyBlock MaterialProperties = new();
        }

        private readonly struct AtomRenderData
        {
            public AtomRenderData(string symbol, Vector3 position)
            {
                Symbol = symbol;
                Position = position;
            }

            public readonly string Symbol;
            public readonly Vector3 Position;
        }

        /// <param name="worldRadius">Radius of a sphere centered on the molecule root that contains every atom, in world units.</param>
        /// <param name="isNewMolecule">True for a newly generated molecule, false when only the atom scale changed.</param>
        public delegate void MoleculeBoundsChangedHandler(float worldRadius, bool isNewMolecule);

        /// <summary>Raised whenever the rendered molecule's bounds change.</summary>
        public event MoleculeBoundsChangedHandler MoleculeBoundsChanged;

        private readonly Dictionary<string, ElementRenderGroup> renderGroups = new();
        private readonly Dictionary<string, Material> generatedMaterials = new();
        private readonly Matrix4x4[] drawBuffer = new Matrix4x4[MaxInstancesPerDraw];

        private Mesh activeAtomMesh;
        private Mesh generatedAtomMesh;
        private bool _shouldRender;

        private bool ShouldRender
        {
            get => _shouldRender && !string.IsNullOrWhiteSpace(smiles);
            set => _shouldRender = value;
        }

        private void Awake() => activeAtomMesh = GetAtomMesh();

        private void Start()
        {
            if (!activeAtomMesh)
            {
                Debug.LogError("Unable to create or locate an atom mesh.");
                return;
            }
        }

        private void OnDestroy()
        {
            foreach (Material material in generatedMaterials.Values)
            {
                if (material == null)
                    continue;

                if (Application.isPlaying)
                    Destroy(material);
                else
                    DestroyImmediate(material);
            }

            generatedMaterials.Clear();

            if (generatedAtomMesh != null)
            {
                if (Application.isPlaying)
                    Destroy(generatedAtomMesh);
                else
                    DestroyImmediate(generatedAtomMesh);
            }
        }

        private void OnValidate() => coordinateScale = Mathf.Max(0.01f, coordinateScale);

        private void Update()
        {
            if (!ShouldRender)
                return;

            Mesh mesh = atomMesh ? atomMesh : activeAtomMesh;
            if (!mesh)
            {
                Debug.Log("No atom mesh found.");
                return;
            }

            foreach (KeyValuePair<string, ElementRenderGroup> pair in renderGroups)
            {
                ElementRenderGroup group = pair.Value;
                if (group.Matrices.Count == 0)
                    continue;

                Material material = materialsList.GetMaterial(pair.Key);
                if (!material)
                    continue;

                DrawInstanced(mesh, material, group);
            }
        }

        public readonly struct Expected<TSuccess, TFailure>
        {
            private readonly TSuccess _successValue;
            private readonly TFailure _failureValue;

            public readonly bool Success;

            public Expected(TSuccess successValue)
            {
                Success = true;

                _successValue = successValue;
                _failureValue = default;
            }

            public Expected(TFailure failureValue)
            {
                Success = false;

                _successValue = default;
                _failureValue = failureValue;
            }

            public TSuccess GetSuccessValue()
            {
                if (!Success)
                    throw new InvalidOperationException("Trying to get Success value but the expected failed.");

                return _successValue;
            }

            public TFailure GetFailureValue()
            {
                if (Success)
                    throw new InvalidOperationException("Trying to get Failure value but the expected succeeded.");

                return _failureValue;
            }
        }
        
        public async Task GenerateAndPrepareMolecule(string smilesString)
        {
            if (smiles == smilesString)
                return;

            smiles = smilesString;

            renderGroups.Clear();
            ShouldRender = false;

            if (string.IsNullOrWhiteSpace(smiles))
            {
                // Nothing to generate: clear every status message left over from the previous input.
                HideGenerationLoading();
                SetActive(invalidSMILES, false);
                SetActive(formulaText, false);
                return;
            }

            ShowGenerationLoading();

            string trimmedSmiles = smiles.Trim();

            try
            {
                using RWMol mol = RWMol.MolFromSmiles(trimmedSmiles);

                if (mol == null)
                {
                    invalidSMILES.gameObject.SetActive(!string.IsNullOrEmpty(smilesString));
                    formulaText.gameObject.SetActive(false);
                    HideGenerationLoading();
                    return;
                }

                formulaText.gameObject.SetActive(true);
                formulaText.text = RDKFuncs.calcMolFormula(mol);

                invalidSMILES.gameObject.SetActive(false);
                RDKFuncs.addHs(mol);

                var result = await LaunchRDKitEmbedingThread(mol, moleculeOptimization);

                if (!result.Success)
                {
                    Debug.Log($"Failed to generate embedding: {result.GetFailureValue()}");
                    HideGenerationLoading();
                    return;
                }

                BuildRenderGroups(result.GetSuccessValue());

                ShouldRender = renderGroups.Count > 0;
                HideGenerationLoading();
            }
            catch (Exception e)
            {
                Debug.LogError($"Error embedding/rendering molecule: {e.Message}");
                ShouldRender = false;
                HideGenerationLoading();
            }
        }

        private static void SetActive(Component component, bool active)
        {
            if (component)
                component.gameObject.SetActive(active);
        }

        private void ShowGenerationLoading()
        {
            if (generatingText)
                generatingText.SetActive(true);
        }

        private void HideGenerationLoading()
        {
            if (generatingText)
                generatingText.SetActive(false);
        }

        private static async Task<Expected<RWMol, Exception>> LaunchRDKitEmbedingThread(RWMol mol, MoleculeOptimization moleculeOptimization)
        {
            try
            {
                mol = new RWMol(mol);

                await Task.Run(() =>
                {
                    int embedResult = DistanceGeom.EmbedMolecule(mol);

                    if (embedResult < 0)
                        mol.compute2DCoords();
                    else
                        OptimizeMolecule(mol, moleculeOptimization);
                });
            }
            catch (Exception e)
            {
                mol.Dispose();
                return new Expected<RWMol, Exception>(e);
            }

            return new Expected<RWMol, Exception>(mol);
        }

        private static void OptimizeMolecule(ROMol mol, MoleculeOptimization moleculeOptimization)
        {
            try
            {
                switch (moleculeOptimization)
                {
                    case MoleculeOptimization.None:
                        break;
                    case MoleculeOptimization.UFF:
                        if (ForceField.UFFHasAllMoleculeParams(mol))
                            ForceField.UFFOptimizeMolecule(mol);
                        break;
                    case MoleculeOptimization.MMFF:
                        if (ForceField.MMFFHasAllMoleculeParams(mol))
                            ForceField.MMFFOptimizeMolecule(mol);
                        break;
                    case MoleculeOptimization.Auto:
                        // MMFF94 is the more accurate field for organic molecules; UFF covers the
                        // elements MMFF has no parameters for.
                        if (ForceField.MMFFHasAllMoleculeParams(mol))
                            ForceField.MMFFOptimizeMolecule(mol);
                        else if (ForceField.UFFHasAllMoleculeParams(mol))
                            ForceField.UFFOptimizeMolecule(mol);
                        else
                            moleculeOptimization = MoleculeOptimization.None;
                        break;
                    default:
                        throw new ArgumentOutOfRangeException(nameof(moleculeOptimization), moleculeOptimization, null);
                }

            }
            catch (Exception e)
            {
                Debug.LogWarning($"Molecule optimization skipped: {e.Message}");
            }
        }

        private void BuildRenderGroups(ROMol mol)
        {
            cachedAtomsData.Clear();

            using (Conformer conformer = mol.getConformer())
            {
                uint atomCount = mol.getNumAtoms();
                for (uint i = 0; i < atomCount; i++)
                {
                    using Atom atom = mol.getAtomWithIdx(i);
                    using Point3D point = conformer.getAtomPos(i);

                    string symbol = atom.getSymbol();
                    Vector3 position = new Vector3((float)point.x, (float)point.y, (float)point.z);

                    cachedAtomsData.Add(new AtomRenderData(symbol, position));
                }
            }

            CenterAtoms();
            ApplyVisualTransforms(isNewMolecule: true);
        }

        // RDKit coordinates are not guaranteed to be centered on the origin. Centering them on the
        // molecule root makes rotation pivot around the molecule and keeps the camera framing valid.
        private void CenterAtoms()
        {
            if (cachedAtomsData.Count == 0)
                return;

            Vector3 min = cachedAtomsData[0].Position;
            Vector3 max = min;
            foreach (AtomRenderData atom in cachedAtomsData)
            {
                min = Vector3.Min(min, atom.Position);
                max = Vector3.Max(max, atom.Position);
            }

            Vector3 center = (min + max) * 0.5f;
            for (int i = 0; i < cachedAtomsData.Count; i++)
            {
                AtomRenderData atom = cachedAtomsData[i];
                cachedAtomsData[i] = new AtomRenderData(atom.Symbol, atom.Position - center);
            }
        }

        private void ApplyVisualTransforms(bool isNewMolecule)
        {
            renderGroups.Clear();

            if (cachedAtomsData.Count == 0)
                return;

            Mesh mesh = atomMesh ? atomMesh : activeAtomMesh;
            float meshRadius = mesh ? MaxComponent(mesh.bounds.extents) : 0.5f;
            float localRadius = 0f;

            foreach (AtomRenderData atom in cachedAtomsData)
            {
                float scaleFactor = GetAtomScale(atom.Symbol) * atomScale;
                Vector3 position = atom.Position * coordinateScale;
                Vector3 scale = Vector3.one * scaleFactor;
                Matrix4x4 matrix = Matrix4x4.TRS(position, Quaternion.identity, scale);

                if (!renderGroups.TryGetValue(atom.Symbol, out ElementRenderGroup group))
                {
                    group = new ElementRenderGroup();
                    renderGroups.Add(atom.Symbol, group);
                }

                group.Matrices.Add(matrix);

                localRadius = Mathf.Max(localRadius, position.magnitude + meshRadius * scaleFactor);
            }

            float rootScale = moleculeRoot ? MaxComponent(moleculeRoot.lossyScale) : 1f;
            MoleculeBoundsChanged?.Invoke(localRadius * rootScale, isNewMolecule);
        }

        private static float MaxComponent(Vector3 v) => Mathf.Max(Mathf.Abs(v.x), Mathf.Abs(v.y), Mathf.Abs(v.z));

        private void DrawInstanced(Mesh mesh, Material material, ElementRenderGroup group)
        {
            int sourceIndex = 0;
            int remaining = group.Matrices.Count;
            var rootMatrix = RootMatrix;

            while (remaining > 0)
            {
                int count = Mathf.Min(MaxInstancesPerDraw, remaining);
                for (int i = 0; i < count; i++)
                    drawBuffer[i] = rootMatrix * group.Matrices[sourceIndex + i];

                Graphics.DrawMeshInstanced(mesh, 0, material, drawBuffer, count, group.MaterialProperties);

                sourceIndex += count;
                remaining -= count;
            }
        }

        private Mesh GetAtomMesh()
        {
            if (atomMesh)
                return atomMesh;

            if (generatedAtomMesh)
                return generatedAtomMesh;

            GameObject sphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            sphere.name = "Generated Atom Mesh Source";
            sphere.hideFlags = HideFlags.DontSave;
            sphere.SetActive(false);

            MeshFilter meshFilter = sphere.GetComponent<MeshFilter>();
            if (meshFilter && meshFilter.sharedMesh)
            {
                generatedAtomMesh = Instantiate(meshFilter.sharedMesh);
                generatedAtomMesh.name = "Generated Atom Sphere Mesh";
            }

            if (Application.isPlaying)
                Destroy(sphere);
            else
                DestroyImmediate(sphere);

            return generatedAtomMesh;
        }

        public void SetAtomScale(float newScale)
        {
            if (Mathf.Approximately(atomScale, newScale)) 
                return;

            atomScale = newScale;
            ApplyVisualTransforms(isNewMolecule: false);
        }

        private static float GetAtomScale(string symbol)
        {
            return symbol switch
            {
                "H" => 0.35f,
                "C" => 0.70f,
                "N" => 0.65f,
                "O" => 0.62f,
                "F" => 0.58f,
                "P" => 0.85f,
                "S" => 0.85f,
                "Cl" => 0.80f,
                "Br" => 0.88f,
                "I" => 0.95f,
                _ => 0.70f
            };
        }
}
}