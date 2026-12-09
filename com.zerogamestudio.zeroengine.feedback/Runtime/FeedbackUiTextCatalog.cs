using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.Feedback
{
    public enum FeedbackUiTextId
    {
        Subtitle,
        TabForm,
        TabHistory,
        CategoryLabel,
        CategoryBug,
        CategoryCrash,
        CategorySuggestion,
        CategoryOther,
        DescriptionLabel,
        ContactLabel,
        AttachmentsLabel,
        CaptureScreenshot,
        AddImage,
        Capturing,
        Copied,
        RemoveAttachment,
        AttachmentHint,
        ShortcutHint,
        ActiveQueueHint,
        ContactPlaceholder,
        AutoCapturedScreenshot
    }

    public static partial class FeedbackTextCatalog
    {
        private static readonly Dictionary<SystemLanguage, string[]> UiTexts = new()
        {
            [SystemLanguage.ChineseSimplified] = new[]
            {
                "自动附带诊断日志",
                "提交",
                "记录",
                "问题类型",
                "程序缺陷",
                "卡顿崩溃",
                "体验建议",
                "其他",
                "问题描述",
                "联系方式（选填）",
                "截图",
                "截取当前画面",
                "选择图片",
                "正在截屏…",
                "已复制",
                "移除",
                "最多 3 张，支持一键截取当前画面",
                "Esc 关闭 · Ctrl+Enter 发送",
                "后台正在同步待发送反馈",
                "邮箱 / QQ / Discord",
                "当前游戏画面"
            },
            [SystemLanguage.ChineseTraditional] = new[]
            {
                "自動附帶診斷日誌",
                "提交",
                "記錄",
                "問題類型",
                "程式缺陷",
                "卡頓崩潰",
                "體驗建議",
                "其他",
                "問題描述",
                "聯絡方式（選填）",
                "截圖",
                "擷取目前畫面",
                "選擇圖片",
                "正在擷取…",
                "已複製",
                "移除",
                "最多 3 張，支援一鍵擷取目前畫面",
                "Esc 關閉 · Ctrl+Enter 傳送",
                "背景正在同步待傳送回饋",
                "信箱 / Discord",
                "目前遊戲畫面"
            },
            [SystemLanguage.English] = new[]
            {
                "Diagnostic logs attached automatically",
                "Report",
                "History",
                "Category",
                "Bug",
                "Crash / Freeze",
                "Suggestion",
                "Other",
                "Description",
                "Contact (optional)",
                "Screenshots",
                "Capture Screen",
                "Add Image",
                "Capturing…",
                "Copied",
                "Remove",
                "Up to 3 images — capture current view or browse",
                "Esc Close · Ctrl+Enter Send",
                "Background delivery active",
                "Email or handle",
                "Game screenshot"
            },
            [SystemLanguage.Japanese] = new[]
            {
                "診断ログは自動で添付されます",
                "送信",
                "履歴",
                "カテゴリ",
                "不具合",
                "フリーズ / クラッシュ",
                "改善提案",
                "その他",
                "詳細",
                "連絡先（任意）",
                "スクリーンショット",
                "画面を撮影",
                "画像を追加",
                "撮影中…",
                "コピー済み",
                "削除",
                "最大3枚まで添付できます",
                "Esc 閉じる・Ctrl+Enter 送信",
                "バックグラウンドで送信中",
                "メールアドレスまたはID",
                "ゲーム画面"
            },
            [SystemLanguage.Korean] = new[]
            {
                "진단 로그가 자동으로 첨부됩니다",
                "작성",
                "기록",
                "유형",
                "버그",
                "멈춤 / 크래시",
                "개선 제안",
                "기타",
                "문제 설명",
                "연락처 (선택)",
                "스크린샷",
                "현재 화면 캡처",
                "이미지 추가",
                "캡처 중…",
                "복사됨",
                "제거",
                "최대 3장까지 첨부할 수 있습니다",
                "Esc 닫기 · Ctrl+Enter 보내기",
                "백그라운드 전송 진행 중",
                "이메일 또는 아이디",
                "현재 게임 화면"
            },
            [SystemLanguage.German] = new[]
            {
                "Diagnoseprotokolle werden automatisch angehängt",
                "Melden",
                "Verlauf",
                "Kategorie",
                "Fehler",
                "Absturz / Lag",
                "Vorschlag",
                "Sonstiges",
                "Beschreibung",
                "Kontakt (optional)",
                "Screenshots",
                "Bildschirm aufnehmen",
                "Bild hinzufügen",
                "Aufnahme…",
                "Kopiert",
                "Entfernen",
                "Bis zu 3 Bilder",
                "Esc Schließen · Strg+Enter Senden",
                "Hintergrundübertragung aktiv",
                "E-Mail oder Benutzername",
                "Spiel-Screenshot"
            },
            [SystemLanguage.French] = new[]
            {
                "Journaux de diagnostic joints automatiquement",
                "Signaler",
                "Historique",
                "Catégorie",
                "Bug",
                "Crash / Gel",
                "Suggestion",
                "Autre",
                "Description",
                "Contact (facultatif)",
                "Captures",
                "Capturer l'écran",
                "Ajouter une image",
                "Capture…",
                "Copié",
                "Retirer",
                "Jusqu'à 3 images",
                "Échap Fermer · Ctrl+Entrée Envoyer",
                "Envoi en arrière-plan actif",
                "E-mail ou identifiant",
                "Capture du jeu"
            },
            [SystemLanguage.Spanish] = new[]
            {
                "Los registros de diagnóstico se adjuntan automáticamente",
                "Reportar",
                "Historial",
                "Categoría",
                "Error",
                "Bloqueo / Cierre",
                "Sugerencia",
                "Otro",
                "Descripción",
                "Contacto (opcional)",
                "Capturas",
                "Capturar pantalla",
                "Añadir imagen",
                "Capturando…",
                "Copiado",
                "Quitar",
                "Hasta 3 imágenes",
                "Esc Cerrar · Ctrl+Enter Enviar",
                "Envío en segundo plano activo",
                "Correo o usuario",
                "Captura del juego"
            },
            [SystemLanguage.Russian] = new[]
            {
                "Диагностические логи прикрепляются автоматически",
                "Отзыв",
                "История",
                "Категория",
                "Ошибка",
                "Вылет / Зависание",
                "Предложение",
                "Другое",
                "Описание",
                "Контакт (необязательно)",
                "Скриншоты",
                "Снять экран",
                "Добавить файл",
                "Снимок…",
                "Скопировано",
                "Удалить",
                "До 3 изображений",
                "Esc Закрыть · Ctrl+Enter Отправить",
                "Идёт фоновая отправка",
                "Email или никнейм",
                "Скриншот игры"
            },
            [SystemLanguage.Portuguese] = new[]
            {
                "Logs de diagnóstico anexados automaticamente",
                "Relatar",
                "Histórico",
                "Categoria",
                "Bug",
                "Travamento / Crash",
                "Sugestão",
                "Outro",
                "Descrição",
                "Contato (opcional)",
                "Capturas",
                "Capturar tela",
                "Adicionar imagem",
                "Capturando…",
                "Copiado",
                "Remover",
                "Até 3 imagens",
                "Esc Fechar · Ctrl+Enter Enviar",
                "Envio em segundo plano ativo",
                "E-mail ou usuário",
                "Captura do jogo"
            },
            [SystemLanguage.Italian] = new[]
            {
                "Log diagnostici allegati automaticamente",
                "Segnala",
                "Cronologia",
                "Categoria",
                "Bug",
                "Blocco / Crash",
                "Suggerimento",
                "Altro",
                "Descrizione",
                "Contatto (facoltativo)",
                "Screenshot",
                "Cattura schermo",
                "Aggiungi immagine",
                "Acquisizione…",
                "Copiato",
                "Rimuovi",
                "Fino a 3 immagini",
                "Esc Chiudi · Ctrl+Invio Invia",
                "Invio in background attivo",
                "Email o contatto",
                "Screenshot di gioco"
            },
            [SystemLanguage.Dutch] = new[]
            {
                "Diagnoselogs worden automatisch bijgevoegd",
                "Melden",
                "Geschiedenis",
                "Categorie",
                "Bug",
                "Vastloper / Crash",
                "Suggestie",
                "Overig",
                "Beschrijving",
                "Contact (optioneel)",
                "Screenshots",
                "Scherm vastleggen",
                "Afbeelding toevoegen",
                "Vastleggen…",
                "Gekopieerd",
                "Verwijderen",
                "Maximaal 3 afbeeldingen",
                "Esc Sluiten · Ctrl+Enter Versturen",
                "Achtergrondverzending actief",
                "E-mail of gebruikersnaam",
                "Spelschermafbeelding"
            },
            [SystemLanguage.Polish] = new[]
            {
                "Logi diagnostyczne są dołączane automatycznie",
                "Zgłoś",
                "Historia",
                "Kategoria",
                "Błąd",
                "Zawieszenie / Crash",
                "Sugestia",
                "Inne",
                "Opis problemu",
                "Kontakt (opcjonalnie)",
                "Zrzuty ekranu",
                "Zrób zrzut ekranu",
                "Dodaj obraz",
                "Zapisywanie…",
                "Skopiowano",
                "Usuń",
                "Do 3 obrazów",
                "Esc Zamknij · Ctrl+Enter Wyślij",
                "Wysyłanie w tle aktywne",
                "E-mail lub nick",
                "Zrzut z gry"
            }
        };

        public static string ResolveUi(FeedbackUiTextId id, string languageCode)
        {
            return ResolveUi(id, ParseLanguage(languageCode));
        }

        internal static string ResolveUi(FeedbackUiTextId id, SystemLanguage language)
        {
            if (language == SystemLanguage.Chinese)
                language = SystemLanguage.ChineseSimplified;
            if (!UiTexts.TryGetValue(language, out string[] values))
                values = UiTexts[SystemLanguage.English];
            int index = (int)id;
            return index >= 0 && index < values.Length ? values[index] : id.ToString();
        }

        internal static int UiLocaleCount => UiTexts.Count;

        public static string ResolveCategoryKey(FeedbackCategory category)
        {
            return category switch
            {
                FeedbackCategory.Bug => "bug",
                FeedbackCategory.Crash => "crash",
                FeedbackCategory.Suggestion => "suggestion",
                _ => "other"
            };
        }

        public static string ResolveCategoryLabel(FeedbackCategory category, string languageCode)
        {
            return category switch
            {
                FeedbackCategory.Bug => ResolveUi(FeedbackUiTextId.CategoryBug, languageCode),
                FeedbackCategory.Crash => ResolveUi(FeedbackUiTextId.CategoryCrash, languageCode),
                FeedbackCategory.Suggestion => ResolveUi(FeedbackUiTextId.CategorySuggestion, languageCode),
                _ => ResolveUi(FeedbackUiTextId.CategoryOther, languageCode)
            };
        }
    }
}
