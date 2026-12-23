three.js r188 (MIT). `three.bundle.min.js`, panelin kullandığı parçaların tek dosyada toplanmış hâlidir.

Yenilemek için boş bir klasörde: `npm i three@0.188.0 esbuild`, `entry.js` dosyasını oraya kopyalayın ve
`npx esbuild entry.js --bundle --format=esm --minify --legal-comments=eof --outfile=three.bundle.min.js` çalıştırın.
