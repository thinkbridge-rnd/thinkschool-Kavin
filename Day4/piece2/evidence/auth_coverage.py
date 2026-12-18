"""Authentication-scope coverage from the CI Cobertura artifacts.

Usage: python -I auth_coverage.py <dir with *.cobertura.xml> [summary.json]

Merges all reports in <dir> (any depth). Cobertura file names are relative to the
QuotesApi project folder. A line is covered if ANY report hit it. A branch is merged
by identity: (file, line, condition number) is covered if any report covers it, so
two reports that cover different branches of one line are combined correctly.
The simpler "max covered per line" figure is printed too, as a cross-check.
"""
import glob, json, re, sys, xml.etree.ElementTree as ET

SCOPE = [  # 20 files, same list as Day4/piece2/README.md section 2
    "Extensions/AuthenticationExtensions.cs", "Extensions/EntraIdAuthenticationExtensions.cs",
    "Extensions/AuthEndpointExtensions.cs",
    "Authorization/CanDeleteOwnQuoteRequirement.cs", "Authorization/CanModifyOwnCollectionRequirement.cs",
    "Authorization/EntraPermissionMapper.cs", "Authorization/OwnerResolver.cs",
    "Services/JwtOptions.cs", "Services/JwtLifetimeValidator.cs", "Services/UnvalidatedJwtReader.cs",
    "Services/TokenService.cs", "Services/PasswordHasher.cs", "Services/AuthenticationErrorOptions.cs",
    "Services/EntraIdOptions.cs", "Services/RefreshTokenService.cs",
    "Repositories/RefreshTokenRepository.cs", "Repositories/UserRepository.cs",
    "Models/User.cs", "Models/RefreshToken.cs", "Models/AuthDtos.cs",
]

def main(root, out=None):
    scope = set(SCOPE)
    hits = {}      # (file, line) -> max hits
    conds = {}     # (file, line, cond number) -> (max covered, weight)
    line_tot = {}  # (file, line) -> total branches on the line
    line_cov = {}  # (file, line) -> max covered branches (simple method)
    seen = set()
    for path in sorted(glob.glob(root + "/**/*.cobertura.xml", recursive=True)):
        for cls in ET.parse(path).getroot().iter("class"):
            fn = cls.get("filename").replace(chr(92), "/")
            if fn not in scope:
                continue
            seen.add(fn)
            for ln in cls.iter("line"):
                k = (fn, int(ln.get("number")))
                hits[k] = max(hits.get(k, 0), int(ln.get("hits")))
                if ln.get("branch") != "True":
                    continue
                c, t = map(int, re.search(r"\((\d+)/(\d+)\)", ln.get("condition-coverage")).groups())
                line_tot[k] = max(line_tot.get(k, 0), t)
                line_cov[k] = max(line_cov.get(k, 0), c)
                cs = list(ln.iter("condition"))
                weight = t // len(cs) if cs else t
                for cd in cs:
                    ck = k + (cd.get("number"),)
                    covered = round(int(cd.get("coverage").rstrip("%")) / 100 * weight)
                    old = conds.get(ck, (0, weight))[0]
                    conds[ck] = (max(old, covered), weight)
    cl = sum(1 for v in hits.values() if v > 0)
    res = {
        "files": len(seen), "lines_covered": cl, "lines_valid": len(hits),
        "branches_covered": sum(c for c, _ in conds.values()),
        "branches_valid": sum(w for _, w in conds.values()),
        "branches_covered_simple_max_per_line": sum(line_cov.values()),
        "branches_valid_simple": sum(line_tot.values()),
        "uncovered_lines": [f"{f}:{n}" for (f, n), v in sorted(hits.items()) if v == 0],
        "missing_scope_files": sorted(scope - seen),
    }
    res["line_pct_rounded"] = round(100 * cl / len(hits), 2)
    res["line_pct_truncated"] = int(10000 * cl / len(hits)) / 100
    text = json.dumps(res, indent=2)
    print(text)
    if out:
        open(out, "w", encoding="utf-8", newline="\n").write(text + "\n")

if __name__ == "__main__":
    main(sys.argv[1], sys.argv[2] if len(sys.argv) > 2 else None)
