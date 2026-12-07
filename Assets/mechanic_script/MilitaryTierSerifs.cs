using UnityEngine;
using UnityEngine.UI;

// Add caps to the Roman tier glyphs without depending on OS font fallback.
[RequireComponent(typeof(Text))]
public sealed class MilitaryTierSerifs : BaseMeshEffect
{
    public override void ModifyMesh(VertexHelper mesh)
    {
        var text = graphic as Text;
        if (!IsActive() || text == null || string.IsNullOrEmpty(text.text)) return;
        int count = 0;
        for (int i = text.text.Length - 1; i >= 0 && text.text[i] == 'I'; i--) count++;
        int vertices = mesh.currentVertCount;
        if (count == 0 || count > 3 || vertices < count * 4) return;
        var corners = new UIVertex[4];
        for (int start = vertices - count * 4; start < vertices; start += 4)
        {
            for (int i = 0; i < 4; i++) mesh.PopulateUIVertex(ref corners[i], start + i);
            float left = corners[0].position.x, right = left, bottom = corners[0].position.y, top = bottom;
            Vector4 uv = Vector4.zero;
            foreach (var corner in corners)
            {
                left = Mathf.Min(left, corner.position.x); right = Mathf.Max(right, corner.position.x);
                bottom = Mathf.Min(bottom, corner.position.y); top = Mathf.Max(top, corner.position.y);
                uv += corner.uv0 * .25f;
            }
            float stem = right - left, thickness = Mathf.Max(stem * .55f, (top - bottom) * .065f);
            if (stem <= 0 || top <= bottom) continue;
            for (int cap = 0; cap < 2; cap++)
            {
                float y = cap == 0 ? bottom : top - thickness;
                for (int i = 0; i < 4; i++)
                {
                    corners[i].position = new Vector3(i < 2 ? left - stem * .6f : right + stem * .6f,
                        i == 0 || i == 3 ? y + thickness : y, corners[i].position.z);
                    corners[i].uv0 = uv;
                }
                mesh.AddUIVertexQuad(corners);
            }
        }
    }
}
