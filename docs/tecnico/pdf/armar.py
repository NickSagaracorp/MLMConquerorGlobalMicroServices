"""Arma los PDF tecnicos: cada fuentes/<nombre>.html -> <nombre>.pdf con Edge sin cabecera.

Uso:  python armar.py            (todas)
      python armar.py signup     (solo las que contengan 'signup' en el nombre)
Comprueba que ningun diagrama Mermaid haya quedado con error de sintaxis.
"""
import pathlib, subprocess, sys, tempfile
import fitz  # PyMuPDF

AQUI = pathlib.Path(__file__).resolve().parent
EDGE = r"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe"
filtro = sys.argv[1] if len(sys.argv) > 1 else ""
mal = 0
for html in sorted((AQUI / "fuentes").glob("*.html")):
    if html.name.startswith("_") or filtro not in html.stem:
        continue
    pdf = AQUI / f"{html.stem}.pdf"
    with tempfile.TemporaryDirectory() as perfil:  # perfil propio: se pueden armar varias a la vez
        subprocess.run([EDGE, "--headless=new", "--disable-gpu", "--no-pdf-header-footer", f"--user-data-dir={perfil}",
                        "--virtual-time-budget=30000", f"--print-to-pdf={pdf}", html.as_uri()],
                       capture_output=True, timeout=180)
    doc = fitz.open(pdf)
    texto = "".join(p.get_text() for p in doc)
    errores = texto.count("Syntax error")
    estado = "OK" if errores == 0 else f"ERROR: {errores} diagrama(s) con error de sintaxis"
    if errores: mal += 1
    print(f"{pdf.name}: {doc.page_count} paginas, {pdf.stat().st_size // 1024} KB - {estado}")
sys.exit(1 if mal else 0)
