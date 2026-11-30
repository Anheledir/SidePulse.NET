"""Pack SidePulse.NET and run a consumer with only a NuGet reference."""
import argparse
from pathlib import Path
import shutil
import subprocess
import tempfile
import xml.etree.ElementTree as ET


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--output', type=Path, help='Copy the tested NuGet and symbol packages here.')
    args = parser.parse_args()
    root = Path(__file__).resolve().parents[1]
    with tempfile.TemporaryDirectory(prefix='sidepulse-nuget-') as folder:
        work = Path(folder)
        feed = work / 'feed'
        consumer = work / 'consumer'
        shutil.copytree(root / 'samples/SidePulse.Consumer', consumer, ignore=shutil.ignore_patterns('bin', 'obj'))
        project = str(root / 'src/SidePulse.Core')
        build_args = ['--artifacts-path', str(work / 'build'), '-p:SidePulsePack=true']
        subprocess.run(['dotnet', 'restore', project, '--locked-mode', *build_args], check=True)
        subprocess.run(['dotnet', 'pack', project, '-c', 'Release', '--no-restore',
                        '-o', str(feed), *build_args], check=True)
        config = ET.Element('configuration')
        sources = ET.SubElement(config, 'packageSources')
        ET.SubElement(sources, 'clear')
        ET.SubElement(sources, 'add', key='tested-package', value=str(feed))
        ET.SubElement(sources, 'add', key='nuget.org', value='https://api.nuget.org/v3/index.json')
        mapping = ET.SubElement(config, 'packageSourceMapping')
        local = ET.SubElement(mapping, 'packageSource', key='tested-package')
        ET.SubElement(local, 'package', pattern='SidePulse.NET')
        public = ET.SubElement(mapping, 'packageSource', key='nuget.org')
        ET.SubElement(public, 'package', pattern='*')
        config_file = work / 'NuGet.Config'
        ET.ElementTree(config).write(config_file, encoding='utf-8', xml_declaration=True)
        subprocess.run(['dotnet', 'restore', '--configfile', str(config_file), '--packages', str(work / 'packages')],
                       cwd=consumer, check=True)
        subprocess.run(['dotnet', 'run', '-c', 'Release', '--no-restore'], cwd=consumer, check=True)
        if args.output is not None:
            args.output.mkdir(parents=True, exist_ok=True)
            for package in feed.iterdir():
                shutil.copy2(package, args.output / package.name)


if __name__ == '__main__':
    main()
