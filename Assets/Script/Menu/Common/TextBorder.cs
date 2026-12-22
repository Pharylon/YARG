using TMPro;
using UnityEngine;

namespace YARG.Menu
{
    /// <summary>
    /// Repeats another text behind it, in a font whose glyphs are that text's grown outwards with hard corners. TextMesh
    /// Pro's own outline can only round them.
    /// </summary>
    [RequireComponent(typeof(TextMeshProUGUI))]
    public class TextBorder : MonoBehaviour
    {
        [SerializeField]
        private TextMeshProUGUI _borderedText;

        private TextMeshProUGUI _border;

        private void Awake()
        {
            _border = GetComponent<TextMeshProUGUI>();
        }

        private void LateUpdate()
        {
            CopyText();
            CopyRect();
        }

        private void CopyText()
        {
            _border.text = _borderedText.text;
            _border.fontSize = _borderedText.fontSize;
            _border.alpha = _borderedText.alpha;
        }

        private void CopyRect()
        {
            var source = _borderedText.rectTransform;
            var target = _border.rectTransform;

            target.anchorMin = source.anchorMin;
            target.anchorMax = source.anchorMax;
            target.pivot = source.pivot;
            target.sizeDelta = source.sizeDelta;
            target.anchoredPosition = source.anchoredPosition;
        }
    }
}
