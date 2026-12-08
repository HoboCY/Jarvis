const CHINESE_SCREEN_VERB = /(看看|看下|看一下|瞧瞧|分析|检查|排查|读一下|识别|截图|截屏)/;
const CHINESE_SCREEN_TARGET = /(屏幕|画面|界面|窗口|桌面上|当前页面|这个页面|这里报错|报错画面|屏幕报错|刚截的图|刚才的图)/;
const CHINESE_DIRECT_CAPTURE = /(截个屏|截屏看看|截一下屏|截图看看|帮我看下屏幕|看看我屏幕)/;
const ENGLISH_SCREEN_PHRASE = /\b(look at|check|see|inspect|read|analyze|what'?s on|what is on)\b.{0,24}\b(my screen|the screen|this screen|current window|my window|screenshot)\b/i;

export function shouldAutoAttachScreenForVoice(text: string): boolean {
  if (typeof text !== "string") {
    return false;
  }

  const trimmed = text.trim();
  if (!trimmed) {
    return false;
  }

  if (CHINESE_DIRECT_CAPTURE.test(trimmed)) {
    return true;
  }

  if (CHINESE_SCREEN_VERB.test(trimmed) && CHINESE_SCREEN_TARGET.test(trimmed)) {
    return true;
  }

  return ENGLISH_SCREEN_PHRASE.test(trimmed);
}
