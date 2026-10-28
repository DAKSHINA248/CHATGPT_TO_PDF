import subprocess, sys, os, re
os.chdir('PdfPreview')
mode, path = sys.argv[1], sys.argv[2]
env = dict(os.environ, PYTHONIOENCODING='utf-8')
# use dotnet tool to write messages to raw files instead: easier to add a new mode
