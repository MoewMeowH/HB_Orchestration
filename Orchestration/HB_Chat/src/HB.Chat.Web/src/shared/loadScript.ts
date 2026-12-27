/** 스크립트 파일을 페이지에 넣고 다 읽히면 끝난다. */
export function loadScript(src: string): Promise<void> {
  return new Promise((done, fail) => {
    const s = document.createElement("script");
    s.src = src;
    s.onload = () => done();
    s.onerror = () => { s.remove(); fail(new Error(src)); };
    document.head.append(s);
  });
}
